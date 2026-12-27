using System;
using ReactiveUI.Binding;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using UniversalHost.Models;
using UniversalHost.Models.Communication;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services.Communication.Serial;
using UniversalHost.Services.Logging;
using UniversalHost.Services.ProjectFiles;
using static UniversalHost.Models.Communication.XcpProtocol;

namespace UniversalHost.Services.Communication;

public static class XcpService
{
    public static XcpClient? Client { get; private set; }
    private static readonly SemaphoreSlim ClientGate = new(1, 1);

    static XcpService()
    {
        GlobalStatus.Instance.WhenAnyValue(x => x.IsConnected)
            .Subscribe(isConnected =>
            {
                if (!isConnected && Client is { } client)
                    _ = DisposeDisconnectedClientAsync(client);
            });
    }

    public static async Task ConnectAsync()
    {
        if (FirmwareImportCoordinator.Instance.IsBusy) throw new InvalidOperationException(Strings.WaitForFirmwareParsingToFinish);
        // 重复入口立即拒绝，不能排队后清理另一个入口刚建立的连接。
        if (!await ClientGate.WaitAsync(0))
            throw new InvalidOperationException(Strings.ConnectionInProgressOrClosingTry);
        try
        {
            if (Client != null)
                throw new InvalidOperationException(Strings.DisconnectTheCurrentDeviceFirst);
            var settings = ProjectSaveService.Instance.Settings;
            Client = await Task.Run(() => new XcpClient(settings));
            try
            {
                await Client.ConnectAsync();
            }
            catch
            {
                try { await Client.DisposeAsync(); }
                catch (Exception ex) { LogService.ForModule(LogModule.Xcp).Error(ex, "连接失败后的 XCP 清理异常"); }
                Client = null;
                GlobalStatus.Instance.IsConnected = false;
                GlobalStatus.Instance.IsMonitoring = false;
                throw;
            }
        }
        finally { ClientGate.Release(); }
    }

    public static async Task DisconnectAsync()
    {
        await ClientGate.WaitAsync();
        try
        {
            if (Client is not { } client)
                return;
            try { await client.DisconnectAsync(); }
            finally
            {
                try { await client.DisposeAsync(); }
                finally
                {
                    Client = null;
                    GlobalStatus.Instance.IsConnected = false;
                    GlobalStatus.Instance.IsMonitoring = false;
                }
            }
        }
        finally { ClientGate.Release(); }
    }

    private static async Task DisposeDisconnectedClientAsync(XcpClient expectedClient)
    {
        try { await DisposeClientAsync(expectedClient); }
        catch (Exception ex) { LogService.ForModule(LogModule.Xcp).Error(ex, "设备连接清理失败"); }
    }

    public static Task DisposeClientAsync() => DisposeClientAsync(null);

    private static async Task DisposeClientAsync(XcpClient? expectedClient)
    {
        await ClientGate.WaitAsync();
        try
        {
            if (expectedClient != null && !ReferenceEquals(Client, expectedClient))
                return;
            if (Client is { } client)
            {
                try { await client.DisposeAsync(); }
                finally { Client = null; }
            }
            GlobalStatus.Instance.IsConnected = false;
            GlobalStatus.Instance.IsMonitoring = false;
        }
        finally { ClientGate.Release(); }
    }
}

public class XcpClient : IAsyncDisposable
{
    // 接收线程顺序填充内存，队列中的帧持有切片。最后一个使用者归还数组。
    private sealed class ReceiveSlab
    {
        public readonly byte[] Buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        private int _references = 1;
        public void Retain() => Interlocked.Increment(ref _references);
        public void Release()
        {
            if (Interlocked.Decrement(ref _references) == 0)
                ArrayPool<byte>.Shared.Return(Buffer);
        }
    }

    // 只包含连续且已校验 LEN 的 DTO，共享同一块接收内存。
    private readonly record struct DaqBatch(ReadOnlyMemory<byte> Data, int Count, ReceiveSlab Slab)
    {
        public DaqBatch Skip(int count)
        {
            var remaining = Data.Span;
            for (int i = 0; i < count; i++)
                remaining = remaining[(BinaryPrimitives.ReadUInt16LittleEndian(remaining) + 4)..];
            return this with { Data = Data[(Data.Length - remaining.Length)..], Count = Count - count };
        }
    }

    // 容量按帧计算。批次大小不固定，溢出时可能只需丢弃最旧批次的前几帧。
    private sealed class DaqQueue(XcpReceiveStatistics statistics)
    {
        private const int Capacity = 1024;
        private readonly DaqBatch[] _items = new DaqBatch[Capacity];
        private readonly Lock _gate = new();
        private readonly Channel<bool> _ready = Channel.CreateBounded<bool>(1);
        private int _head, _tail, _frames;
        private bool _closed;

        public void Enqueue(DaqBatch batch)
        {
            lock (_gate)
            {
                if (_closed)
                {
                    statistics.RecordInactiveDaq(batch.Count);
                    return;
                }
                int excess = _frames + batch.Count - Capacity;
                if (excess > 0) statistics.RecordQueueDrop(excess);
                while (excess > 0)
                {
                    ref var oldest = ref _items[_head];
                    if (excess < oldest.Count)
                    {
                        oldest = oldest.Skip(excess);
                        _frames -= excess;
                        break;
                    }
                    excess -= oldest.Count;
                    RemoveFirst().Slab.Release();
                }
                batch.Slab.Retain();
                _items[_tail] = batch;
                _tail = (_tail + 1) % Capacity;
                if (_frames == 0) _ready.Writer.TryWrite(true);
                _frames += batch.Count;
            }
        }

        private DaqBatch RemoveFirst()
        {
            var batch = _items[_head];
            _items[_head] = default;
            _head = (_head + 1) % Capacity;
            _frames -= batch.Count;
            return batch;
        }

        public async IAsyncEnumerable<DaqBatch> ReadAllAsync()
        {
            await foreach (var _ in _ready.Reader.ReadAllAsync())
            {
                while (true)
                {
                    DaqBatch batch;
                    lock (_gate)
                    {
                        if (_frames == 0) break;
                        batch = RemoveFirst();
                    }
                    yield return batch;
                }
            }
        }

        public void Complete()
        {
            lock (_gate)
            {
                _closed = true;
                _ready.Writer.TryComplete();
            }
        }
    }

    private sealed record DaqInput(DaqQueue Queue, Task Completion, string Channels);
    private volatile DaqInput? _daqInput;
    private readonly SemaphoreSlim _daqOperation = new(1, 1);

    private volatile TaskCompletionSource<byte[]>? _ctoTcs;

    private readonly struct SendItem
    {
        public readonly IMemoryOwner<byte> Owner;
        public readonly int Length;
        public readonly TaskCompletionSource Sent;

        public SendItem(IMemoryOwner<byte> owner, int length, TaskCompletionSource sent)
        {
            Owner = owner;
            Length = length;
            Sent = sent;
        }
    }

    private readonly Channel<SendItem> _highQueue = Channel.CreateUnbounded<SendItem>(
                                        new UnboundedChannelOptions
                                        {
                                            SingleReader = true,
                                            SingleWriter = false
                                        });

    private readonly ICommService _comm;
    private readonly DeviceConfig _deviceConfig;
    private readonly IDisposable _session;
    private readonly SerialConnectionOptions? _serialOptions;
    private readonly Lock _disposeGate = new();
    private Task? _disposeTask;
    private int _started;
    private int _disconnecting;

    private readonly CancellationTokenSource _cts = new();

    private readonly SemaphoreSlim _ctoSemaphore = new(1, 1);

    private readonly MemoryPool<byte> _pool = MemoryPool<byte>.Shared;

    public XcpReceiveStatistics ReceiveStatistics { get; } = new();

    private int _ctr;

    private readonly int _timeoutMs;

    private Task? _txTask;
    private Task? _rxTask;
    private Task? _heartbeatTask;

    private XcpStd Std { get; init; }
    private XcpCal Cal { get; init; }
    private XcpDaq Daq { get; init; }

    public struct DeviceResponse
    {
        public XcpProtocol.Std.ConnectResponse ConnectRes;
        public XcpProtocol.Std.GetStatusResponse GetStatusRes;
        public XcpProtocol.Daq.GetDaqListInfoResponse GetDaqListInfoRes;
    }
    public DeviceResponse DeviceStatus = default;

    public XcpClient() : this(ProjectSaveService.Instance.Settings) { }

    internal XcpClient(ProjectSettings settings, Func<ICommService>? createCommService = null)
    {
        _deviceConfig = settings.DeviceConfig;
        var mode = settings.DeviceConfig.Mode;
        _serialOptions = mode == CommunicationMode.Serial ? new SerialConnectionOptions(settings.SerialConfig) : null;
        _timeoutMs = mode == CommunicationMode.Serial
            ? _serialOptions!.TimeoutMilliseconds : settings.UdpConfig.TimeoutMilliseconds;
        if (_timeoutMs <= 0)
            throw new InvalidOperationException(Strings.XCPTimeoutMustBePositive);
        _session = CommunicationSessionCoordinator.AcquireXcp(mode, _serialOptions);
        try
        {
            _comm = createCommService?.Invoke() ?? (mode switch
            {
                CommunicationMode.UDP => new UdpService(settings.UdpConfig.LocalAddress, settings.UdpConfig.XcpLocalPort,
                    settings.UdpConfig.RemoteAddress, settings.UdpConfig.XcpRemotePort,
                    receiveBufferSize: 4 * 1024 * 1024),
                CommunicationMode.Serial => new SerialTransportService(_serialOptions!, SerialProtocol.Xcp,
                    ReceiveStatistics.RecordMalformedDatagram),
                _ => throw new NotSupportedException(Strings.UnsupportedXCPTransport)
            });
        }
        catch
        {
            _session.Dispose();
            throw;
        }

        Std = new XcpStd(this);
        Cal = new XcpCal(this);
        Daq = new XcpDaq(this);
    }
    public async Task ConnectAsync()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException(Strings.XCPSessionAlreadyConnected);
        try
        {
            _txTask = Task.Run(() => RunLoopAsync(SenderLoop));
            _rxTask = Task.Run(() => RunLoopAsync(ReceiverLoop));
            DeviceStatus.ConnectRes = await Std.ConnectAsync();
            DeviceStatus.GetStatusRes = await Std.GetStatusAsync();
            lock (_disposeGate)
            {
                _cts.Token.ThrowIfCancellationRequested();
                GlobalStatus.Instance.IsConnected = true;
                _heartbeatTask = Task.Run(() => RunLoopAsync(HeartbeatLoop));
            }
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }
    public async Task DisconnectAsync()
    {
        if (Interlocked.Exchange(ref _disconnecting, 1) != 0)
            throw new InvalidOperationException(Strings.XCPDisconnecting);
        try
        {
            if (_heartbeatTask != null)
                await _heartbeatTask;
            await StopDaq();
            await Std.DisconnectAsync();
        }
        finally
        {
            await DisposeAsync();
        }
    }

    public async Task ExecuteUserCmd(byte subCommand)
    {
        await Std.UserCmdAsync(subCommand, []);
    }

    private async Task<TResponse> SendCtoAsync<TCommand, TParams, TResponse>(TParams args)
                        where TCommand : IXcpCommand<TParams, TResponse>
    {
        await _ctoSemaphore.WaitAsync(_cts.Token);
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            IMemoryOwner<byte> owner = _pool.Rent(280);
            ushort ctr = (ushort)Interlocked.Increment(ref _ctr);
            try
            {
                Memory<byte> mem = owner.Memory;
                int xcpLen = TCommand.Encode(mem.Span[4..], args);

                BinaryPrimitives.WriteUInt16LittleEndian(mem.Span, (ushort)xcpLen);
                BinaryPrimitives.WriteUInt16LittleEndian(mem.Span[2..], ctr);

                _ctoTcs = tcs;

                // 入队成功后由发送线程归还内存。
                await _highQueue.Writer.WriteAsync(new SendItem(owner, xcpLen + 4, sent), _cts.Token);
            }
            catch
            {
                owner.Dispose();
                throw;
            }

            // 队列等待及请求线上发送不计为设备应答超时。
            await sent.Task.WaitAsync(_cts.Token);
            TimeSpan responseTimeout = _serialOptions?.GetResponseTimeout(
                (DeviceStatus.ConnectRes.MaxCtoLen == 0 ? byte.MaxValue : DeviceStatus.ConnectRes.MaxCtoLen) + 7)
                ?? TimeSpan.FromMilliseconds(_timeoutMs);
            try
            {
                byte[] raw = await tcs.Task.WaitAsync(responseTimeout, _cts.Token);
                return TCommand.Decode(raw, DeviceStatus.ConnectRes.IsLittleEndian);
            }
            catch (TimeoutException ex)
            {
                throw new TimeoutException(Strings.XCPCTRTimedOutAfterMs(typeof(TCommand).Name, ctr, responseTimeout.TotalMilliseconds), ex);
            }
        }
        finally
        {
            Interlocked.CompareExchange(ref _ctoTcs, null, tcs);
            _ctoSemaphore.Release();
        }
    }
    public int CalculateByteLen(byte sizeOfSymbolInAg)
    {
        return DeviceStatus.ConnectRes.Granularity switch
        {
            XcpProtocol.Std.AddressGranularity.Byte => sizeOfSymbolInAg,
            XcpProtocol.Std.AddressGranularity.Word => sizeOfSymbolInAg * 2,
            _ => sizeOfSymbolInAg * 4,
        };
    }
    public byte CalculateAgLen(byte sizeOfSymbolInBytes)
    {
        return CalculateAgLenOfValue(DeviceStatus.ConnectRes.Granularity, sizeOfSymbolInBytes);
    }
    public ushort ReadUInt16(ReadOnlySpan<byte> buffer)
    {
        if (DeviceStatus.ConnectRes.IsLittleEndian)
        {
            return BinaryPrimitives.ReadUInt16LittleEndian(buffer);
        }
        else
        {
            return BinaryPrimitives.ReadUInt16BigEndian(buffer);
        }
    }
    /// <summary>
    /// 使用SHORT_UPLOAD指令将指定的变量值上传至上位机。适用于低频传输，如数据标定。
    /// </summary>
    /// <param name="symbolRuntime"></param>
    /// <returns></returns>
    public async Task UploadSymbol(SymbolRuntime symbolRuntime)
    {
        CalibrationPreflight.ValidateAccess(ProjectSaveService.Instance.Settings.DeviceConfig, symbolRuntime,
            CalculateByteLen(1), DeviceStatus.ConnectRes.IsLittleEndian);
        Span<byte> buffer = stackalloc byte[8];

        byte agLen = CalculateAgLenOfValue(DeviceStatus.ConnectRes.Granularity, symbolRuntime.ValueSizeInBytes);
        buffer = await Std.ShortUploadAsync(agLen, symbolRuntime.Symbol.ActualAddress);
        symbolRuntime.UpdateValueFromBytes(buffer, DeviceStatus.ConnectRes.IsLittleEndian);
        symbolRuntime.ValueToString();
    }
    /// <summary>
    /// 使用SHORT_UPLOAD指令将指定的变量值上传至上位机。适用于低频传输。
    /// </summary>
    /// <param name="lenInByte">长度，单位字节</param>
    /// <param name="addr">32bit地址</param>
    /// <returns></returns>
    public async Task<byte[]> UploadSymbol(byte lenInByte, uint addr)
    {
        byte agLen = CalculateAgLenOfValue(DeviceStatus.ConnectRes.Granularity, lenInByte);
        return await Std.ShortUploadAsync(agLen, addr);
    }
    public Task<byte[]> UploadAgAsync(byte agNumber, uint agAddress)
    {
        return Std.ShortUploadAsync(agNumber, agAddress);
    }
    /// <summary>
    /// 将标定值下载至设备。同时根据UI字符串更新Value值和ValueHistory。
    /// </summary>
    /// <param name="symbolRuntime"></param>
    /// <returns></returns>
    public async Task<bool> DownloadSymbol(SymbolRuntime symbolRuntime)
    {
        return await DownloadSymbols([symbolRuntime]) > 0;
    }

    private readonly SemaphoreSlim _calibrationGate = new(1, 1);
    public Task<int> DownloadSymbols(IEnumerable<SymbolRuntime> symbols) => DownloadSymbols(symbols, null);

    internal async Task<int> DownloadSymbols(IEnumerable<SymbolRuntime> symbols, CalibrationDownload? progress)
    {
        try
        {
            int written = await DownloadSymbols(symbols, null, null, progress);
            OperationContext.Ui("calibration_commit", "ok", LogModule.Calibration).Information("标定批次完成 {Written}", written);
            return written;
        }
        catch (Exception ex)
        {
            OperationContext.Ui("calibration_commit", "failed", LogModule.Calibration).Warning("标定失败 {Reason}", ex.Message);
            throw;
        }
    }

    internal async Task<int> DownloadSymbols(IEnumerable<SymbolRuntime> symbols, IReadOnlyDictionary<Guid, string>? values,
        Action<Guid, bool>? trackWrite, CalibrationDownload? progress = null)
    {
        if (!await _calibrationGate.WaitAsync(0)) throw new InvalidOperationException(Strings.CalibrationBatchAlreadyRunning);
        try
        {
            // Materialize and validate the WHOLE batch before the first request.
            var device = ProjectSaveService.Instance.Settings.DeviceConfig;
            var items = symbols.ToArray();
            int granularity = CalculateByteLen(1);
            bool littleEndian = DeviceStatus.ConnectRes.IsLittleEndian;
            // Preflight stops at the first invalid variable. No writes have started yet.
            IReadOnlyList<PreparedCalibration> batch;
            try
            {
                batch = CalibrationPreflight.Prepare(device, items, granularity, littleEndian, values);
                byte[] frame = new byte[16];
                foreach (var item in batch)
                {
                    int length = XcpProtocol.Cal.ShortDownloadCommand.Encode(frame, new XcpProtocol.Cal.ShortDownloadParams
                    {
                        Address = item.Address,
                        Ag = DeviceStatus.ConnectRes.Granularity,
                        IsLittleEndian = DeviceStatus.ConnectRes.IsLittleEndian,
                        Data = item.Bytes
                    });
                    if (length > DeviceStatus.ConnectRes.MaxCtoLen)
                        throw new InvalidOperationException(Strings.CalibrationFrameExceedsMAXCTO(item.Runtime.Symbol.Name));
                }
            }
            catch
            {
                if (progress != null) progress.Failed = 1;
                throw;
            }
            if (progress != null) progress.Unchanged = batch.Count(item => !item.HasChanged);
            int written = 0;
            foreach (var item in batch)
            {
                if (!item.HasChanged) continue;
                trackWrite?.Invoke(item.Runtime.Symbol.Id, false);
                try
                {
                    await Cal.ShortDownloadAsync(item.Address, item.Bytes);
                }
                catch
                {
                    if (progress != null) progress.Failed = 1;
                    throw;
                }
                if (progress != null) progress.Written++;
                trackWrite?.Invoke(item.Runtime.Symbol.Id, true);
                item.Runtime.UpdateValueFromBytes(item.Bytes, true);
                item.Runtime.ValueToString();
                written++;
                new OperationContext(values == null ? OperationSource.Ui : OperationSource.Mcp, "calibration_write")
                    .Result("confirmed", LogModule.Calibration).ForContext("EventType", "CalibrationChanged")
                    .ForContext("SymbolId", item.Runtime.Symbol.Id)
                    .ForContext("SymbolAddress", item.Address)
                    .ForContext("SymbolSourceFile", item.Runtime.Symbol.SourceFileName)
                    .Information("CAL {SymbolName:l}: {OldValue:l} -> {NewValue:l}", item.Runtime.Symbol.Name, item.OldValue, item.NewValue);
            }
            return written;
        }
        finally { _calibrationGate.Release(); }
    }

    public async Task StartDaq(IReadOnlyList<SymbolRuntime> runtimes)
    {
        await _daqOperation.WaitAsync(_cts.Token);
        try
        {
            if (Volatile.Read(ref _disconnecting) != 0 || _daqInput != null)
                throw new InvalidOperationException(Strings.XCPDisconnectingOrMonitoringAlreadyActive);

            var connection = DeviceStatus.ConnectRes;
            var layouts = await Task.Run(() =>
            {
                var result = XcpDaqLayout.Create(runtimes, connection, runtime =>
                    CalibrationPreflight.ValidateAccess(_deviceConfig, runtime, (int)connection.Granularity, connection.IsLittleEndian));
                foreach (var runtime in runtimes)
                {
                    _cts.Token.ThrowIfCancellationRequested();
                    runtime.SampleHistory.PrepareStorage();
                }
                return result;
            }, _cts.Token);

            if (_serialOptions != null)
            {
                LogService.ForModule(LogModule.Monitoring).Information(
                    "串口 DAQ 接收建议预算 {Budget:F0} 字节/秒；各通道单帧上限 {FrameLengths}，事件频率由固件决定",
                    _serialOptions.SuggestedReceiveBytesPerSecond, string.Join("，", layouts.Select(layout =>
                        Strings.Bytes(layout.ChannelId, XcpDaqLayout.GetFrameLength(layout.DtoLength, true)))));
            }

            await ConfigureAndStartDaqAsync(layouts);
        }
        finally { _daqOperation.Release(); }
    }

    private async Task ConfigureAndStartDaqAsync(XcpDaqLayout[] layouts)
    {
        string command = "";
        string channels = string.Join("、", layouts.Select(layout => layout.ChannelId));
        XcpDaqLayout? activeList = null;

        Task<T> Run<T>(string name, Func<Task<T>> send, XcpDaqLayout? layout = null)
        {
            command = name;
            activeList = layout;
            return send();
        }

        try
        {
            await Run("FREE_DAQ", Daq.FreeDaqAsync);
            await Run("ALLOC_DAQ", () => Daq.AllocDaqAsync((ushort)layouts.Length));
            foreach (var layout in layouts)
                await Run("ALLOC_ODT", () => Daq.AllocOdtAsync(layout.List), layout);
            foreach (var layout in layouts)
                await Run("ALLOC_ODT_ENTRY", () => Daq.AllocOdtEntryAsync((byte)layout.Entries.Length, layout.List), layout);
            foreach (var layout in layouts)
            {
                await Run("SET_DAQ_PTR", () => Daq.SetDaqPtrAsync(layout.List, 0, 0), layout);
                foreach (var entry in layout.Entries)
                    await Run("WRITE_DAQ", () => Daq.WriteDaqAsync(entry.SizeInAg, entry.Address), layout);
            }
            foreach (var layout in layouts)
                await Run("SET_DAQ_LIST_MODE", () => Daq.SetDaqListModeAsync(layout.List, layout.ChannelId), layout);

            // XCPlite 的 FIRST_PID 可以重复，DTO 中的 List 编号就是 layouts 下标。
            foreach (var layout in layouts)
                await Run("START_STOP_DAQ_LIST (Select)", () => Daq.SelectDaqListAsync(layout.List), layout);

            foreach (var layout in layouts)
                foreach (var entry in layout.Entries)
                    entry.Runtime.ClearHistory();
            OpenDaqInput(layouts, channels);
            await Run("START_STOP_SYNCH (Start)", Daq.StartSynchAsync);
            GlobalStatus.Instance.IsMonitoring = true;
        }
        catch (Exception ex)
        {
            var context = activeList == null ? channels : $"{activeList.ChannelId}（List {activeList.List}）";
            var reason = Strings.ChannelFailedToExecute(context, command, ex.Message);
            if (_daqInput != null)
            {
                try
                {
                    await Daq.StopSynchAsync();
                    // START 超时后的迟到应答可能被 STOP 收到。用现有状态命令确认设备已停止。
                    if (ex is TimeoutException && (await Std.GetStatusAsync()).DaqRunning)
                        throw new InvalidOperationException(Strings.GETSTATUSReportsDAQStillRunning);
                }
                catch (Exception stopEx)
                {
                    GlobalStatus.Instance.IsConnected = false;
                    throw new InvalidOperationException(
                        Strings.DeviceStopUnconfirmedAfterSTARTSTOP(reason, stopEx.Message), ex);
                }
                finally
                {
                    await CloseDaqInputAsync();
                    foreach (var layout in layouts)
                        foreach (var entry in layout.Entries)
                            entry.Runtime.ClearHistory();
                }
            }
            if (!_cts.IsCancellationRequested)
            {
                try { await Daq.FreeDaqAsync(); }
                catch (Exception cleanup)
                {
                    throw new InvalidOperationException(Strings.FREEDAQCleanupFailed(reason, cleanup.Message), ex);
                }
            }
            throw new InvalidOperationException(reason, ex);
        }
    }

    public async Task StopDaq()
    {
        await _daqOperation.WaitAsync(_cts.Token);
        try
        {
            if (_daqInput == null && !DeviceStatus.GetStatusRes.DaqRunning)
                return;
            try { await Daq.StopSynchAsync(); }
            catch (Exception ex)
            {
                var context = _daqInput == null ? Strings.Device : Strings.ChannelNumber(_daqInput.Channels);
                throw new InvalidOperationException(
                    Strings.STARTSTOPSYNCHStopAllFailed(context, ex.Message), ex);
            }

            await CloseDaqInputAsync();
            DeviceStatus.GetStatusRes.DaqRunning = false;
            GlobalStatus.Instance.IsMonitoring = false;
        }
        finally { _daqOperation.Release(); }
    }

    // 每轮采集独占队列和采集布局。关闭写端后，读端处理完已入队的帧才允许导出或再次启动。
    private void OpenDaqInput(XcpDaqLayout[] layouts, string channels)
    {
        var queue = new DaqQueue(ReceiveStatistics);
        var completion = Task.Run(() => RunLoopAsync(() => DaqLoop(queue, layouts)));
        _daqInput = new(queue, completion, channels);
    }

    private async Task CloseDaqInputAsync()
    {
        var input = _daqInput;
        if (input == null) return;
        _daqInput = null;
        input.Queue.Complete();
        await input.Completion;
    }

    private async Task SenderLoop()
    {
        await foreach (var item in _highQueue.Reader.ReadAllAsync(_cts.Token))
            await SendInternal(item);
    }

    private async Task SendInternal(SendItem item)
    {
        try
        {
            await _comm.SendAsync(item.Owner.Memory[..item.Length], _cts.Token);
            item.Sent.TrySetResult();
        }
        catch (Exception ex)
        {
            item.Sent.TrySetException(ex);
            throw;
        }
        finally
        {
            //不管是否发送成功都要归还内存
            item.Owner.Dispose();
        }
        // response 在 ReceiverLoop 处理
    }
    /// <summary>
    /// 记录上一次收到有效数据包的时间，用于间隔1s发送心跳。
    /// </summary>
    private long _lastActivityTimestamp = Stopwatch.GetTimestamp();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ResetHeartbeatTimer()
    {
        Interlocked.Exchange(ref _lastActivityTimestamp, Stopwatch.GetTimestamp());
    }
    private async Task ReceiverLoop()
    {
        const int maxDatagram = ushort.MaxValue + 4;
        var slab = new ReceiveSlab();
        int used = 0;
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                if (slab.Buffer.Length - used < maxDatagram)
                {
                    var next = new ReceiveSlab();
                    slab.Release();
                    slab = next;
                    used = 0;
                }
                var destination = slab.Buffer.AsMemory(used, maxDatagram);
                int len = await _comm.ReceiveAsync(destination, _cts.Token);
                if (len <= 0) continue;
                used += len;
                DispatchDatagram(destination[..len], slab);
            }
        }
        finally { slab.Release(); }
    }

    private void DispatchDatagram(ReadOnlyMemory<byte> datagram, ReceiveSlab slab)
    {
        int len = datagram.Length;
        ReceiveStatistics.RecordDatagram();

        // 下位机会将多个带 LEN/CTR 的 XCP 帧合并在同一个 UDP 数据报中。
        int offset = 0, start = 0, count = 0;
        DaqInput? input = null;
        while (offset < len)
        {
            if (len - offset < 5)
            {
                ReceiveStatistics.RecordMalformedDatagram();
                LogService.ForModule(LogModule.Xcp).Warning("XCP 数据报帧头不完整：长度 {Length}，偏移 {Offset}", len, offset);
                break;
            }

            int payloadLength = BinaryPrimitives.ReadUInt16LittleEndian(datagram.Span.Slice(offset, 2));
            if (payloadLength == 0 || payloadLength > len - offset - 4)
            {
                ReceiveStatistics.RecordMalformedDatagram();
                LogService.ForModule(LogModule.Xcp).Warning("XCP 数据报帧长度无效：LEN={PayloadLength}，长度 {Length}，偏移 {Offset}", payloadLength, len, offset);
                break;
            }

            int frameLength = payloadLength + 4;
            ReadOnlyMemory<byte> frame = datagram.Slice(offset, frameLength);
            // One counter per XCP message, including CRM/EV/SERV and every
            // message inside an accumulated UDP datagram. ushort wraps normally.
            ReceiveStatistics.RecordCounter(BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[2..]));
            byte pid = frame.Span[4];
            ResetHeartbeatTimer();

            if (pid < XcpDaqLayout.ReservedPid)
            {
                if (count == 0)
                {
                    start = offset;
                    input = _daqInput;
                }
                count++;
                offset += frameLength;
                // 限制单次占用解析线程的帧数，不跨数据报等待拼批。
                if (count == 64)
                {
                    SubmitDaq(input, datagram[start..offset], count, slab);
                    count = 0;
                }
                continue;
            }

            if (count > 0)
            {
                SubmitDaq(input, datagram[start..offset], count, slab);
                count = 0;
            }
            if (pid == 0xFF || pid == 0xFE)
                HandleCto(frame[4..]);
            // EV (0xFD) 和 SERV (0xFC) 是异步消息，不能完成正在等待的命令。
            offset += frameLength;
        }
        // 尾部损坏时仍提交此前已完整校验的帧。
        if (count > 0) SubmitDaq(input, datagram[start..offset], count, slab);
    }
    private void HandleCto(ReadOnlyMemory<byte> data)
    {
        var tcs = Interlocked.Exchange(ref _ctoTcs, null);
        tcs?.TrySetResult(data.ToArray());
    }
    private void SubmitDaq(DaqInput? input, ReadOnlyMemory<byte> data, int count, ReceiveSlab slab)
    {
        if (input == null)
        {
            ReceiveStatistics.RecordInactiveDaq(count);
            return;
        }

        ReceiveStatistics.RecordDaqReceived(count);
        input.Queue.Enqueue(new DaqBatch(data, count, slab));
    }

    private async Task DaqLoop(DaqQueue queue, XcpDaqLayout[] layouts)
    {
        await foreach (var batch in queue.ReadAllAsync())
        {
            try
            {
                var remaining = batch.Data.Span;
                while (!remaining.IsEmpty)
                {
                    int length = BinaryPrimitives.ReadUInt16LittleEndian(remaining) + 4;
                    DecodeDaq(remaining[..length], layouts);
                    remaining = remaining[length..];
                }
            }
            finally
            {
                batch.Slab.Release();
            }
        }
    }

    private void DecodeDaq(ReadOnlySpan<byte> frame, XcpDaqLayout[] layouts)
    {
        try
        {
            if (!XcpDaqLayout.TryReadList(frame, out ushort list))
            {
                ReceiveStatistics.RecordParseError();
                return;
            }
            if (list >= layouts.Length)
            {
                ReceiveStatistics.RecordUnknownDaqList();
                return;
            }

            var layout = layouts[list];
            if (!layout.MatchesPacketLength(frame.Length, _serialOptions != null))
            {
                ReceiveStatistics.RecordParseError();
                return;
            }

            foreach (var entry in layout.Entries)
                entry.Runtime.UpdateValueFromBytes(frame.Slice(entry.Offset, entry.Width), true);
            ReceiveStatistics.RecordDaqDecoded();
        }
        catch (Exception ex)
        {
            ReceiveStatistics.RecordParseError();
            NotificationService.Show(Strings.DAQParsingError, ex.Message, NotificationType.Warning);
            Debug.WriteLine(ex);
        }
    }

    private async Task HeartbeatLoop()
    {
        long intervalTicks = Stopwatch.Frequency; // 1 秒对应的 ticks
        long lastDiagnosticsTimestamp = Stopwatch.GetTimestamp();
        long lastErrorCount = 0;
        long lastInactiveDaqCount = 0;

        while (!_cts.IsCancellationRequested && Volatile.Read(ref _disconnecting) == 0)
        {
            await Task.Delay(50, _cts.Token);

            if (Volatile.Read(ref _disconnecting) != 0)
                break;

            long now = Stopwatch.GetTimestamp();
            if (now - lastDiagnosticsTimestamp >= intervalTicks)
            {
                lastDiagnosticsTimestamp = now;
                var stats = ReceiveStatistics.Snapshot();
                if (stats.InactiveDaqFrames != lastInactiveDaqCount)
                {
                    lastInactiveDaqCount = stats.InactiveDaqFrames;
                    LogService.ForModule(LogModule.Xcp).Verbose("XCP 监控未运行时忽略 DTO：累计={Ignored}", stats.InactiveDaqFrames);
                }
                long errorCount = stats.CounterGapFrames + stats.DuplicateOrReorderedFrames +
                    stats.QueueDrops + stats.UnknownDaqListFrames + stats.ParseErrors + stats.MalformedDatagrams;
                if (errorCount != lastErrorCount)
                {
                    lastErrorCount = errorCount;
                    LogService.ForModule(LogModule.Xcp).Warning("XCP 接收累计诊断：CTR前向缺口={CounterGaps}，重复/乱序={Reordered}，DAQ队列丢帧={QueueDrops}，未知DAQ列表={UnknownDaqList}，解析失败={ParseErrors}，无效数据报文={Malformed}，DAQ接收/解析={Received}/{Decoded}",
                        stats.CounterGapFrames, stats.DuplicateOrReorderedFrames, stats.QueueDrops,
                        stats.UnknownDaqListFrames, stats.ParseErrors, stats.MalformedDatagrams,
                        stats.DaqReceived, stats.DaqDecoded);
                }
            }
            if (_daqOperation.CurrentCount == 0) continue;
            long last = Interlocked.Read(ref _lastActivityTimestamp);

            // 1 秒内有过通信，跳过
            if ((now - last) < intervalTicks)
                continue;

            // 发送前再次确认，消除 50ms 轮询窗口的竞态
            if ((Stopwatch.GetTimestamp() - Interlocked.Read(ref _lastActivityTimestamp)) < intervalTicks)
                continue;

            try
            {
                DeviceStatus.GetStatusRes = await Std.GetStatusAsync();
                _cts.Token.ThrowIfCancellationRequested();
                GlobalStatus.Instance.IsConnected = true;

                // 心跳本身也是一次有效通信，更新时间戳避免连续发送
                Interlocked.Exchange(ref _lastActivityTimestamp, Stopwatch.GetTimestamp());
                continue;
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                LogService.ForModule(LogModule.Xcp).Warning(ex, "[心跳警告] GET_STATUS 响应超时，正在尝试通过 SYNCH 命令重新同步。{Reason}", ex.Message);
            }
            catch (Exception unknownEx)
            {
                NotificationService.Show(Strings.DisconnectedTitle, Strings.UnexpectedHeartbeatError(unknownEx.Message), NotificationType.Error);
                LogService.ForModule(LogModule.Xcp).Error(unknownEx, "[心跳未知错误] 通信组件发生异常: {Reason}", unknownEx.Message);
                GlobalStatus.Instance.IsConnected = false;
                break;
            }

            try
            {
                await Std.SyncAsync();
                _cts.Token.ThrowIfCancellationRequested();
                LogService.ForModule(LogModule.Xcp).Information("[心跳恢复] SYNCH 命令重新同步成功，链路已恢复。");
                GlobalStatus.Instance.IsConnected = true;

                Interlocked.Exchange(ref _lastActivityTimestamp, Stopwatch.GetTimestamp());
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                break;
            }
            catch (Exception syncEx)
            {
                NotificationService.Show(Strings.DisconnectedTitle, Strings.DeviceConnectionTimedOut(syncEx.Message), NotificationType.Error);
                LogService.ForModule(LogModule.Xcp).Error(syncEx, "[心跳错误] SYNCH 命令重新同步失败。下位机失联。{Reason}", syncEx.Message);
                GlobalStatus.Instance.IsConnected = false;
                break;
            }
        }
    }

    private async Task RunLoopAsync(Func<Task> loop)
    {
        try { await loop(); }
        catch (Exception) when (_cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            LogService.ForModule(LogModule.Xcp).Error(ex, "XCP 收发任务异常，终止设备会话");
            _ctoTcs?.TrySetException(ex);
            _cts.Cancel();
            GlobalStatus.Instance.IsConnected = false;
            GlobalStatus.Instance.IsMonitoring = false;
            // 不在当前任务内等待自己的结束；所有入口都共享同一份清理任务。
            _ = Task.Run(async () =>
            {
                try { await DisposeAsync(); }
                catch (Exception cleanupEx) { LogService.ForModule(LogModule.Xcp).Error(cleanupEx, "XCP 会话清理失败"); }
            });
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
            return new ValueTask(_disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        _cts.Cancel();
        _ctoTcs?.TrySetCanceled(_cts.Token);
        _highQueue.Writer.TryComplete();
        try
        {
            // 先关闭底层，确保取消/拔出串口时读写任务能够结束。
            await _comm.DisposeAsync();
        }
        finally
        {
            if (_rxTask != null) await _rxTask;
            if (_txTask != null) await _txTask;
            if (_heartbeatTask != null) await _heartbeatTask;
            while (_highQueue.Reader.TryRead(out var item))
            {
                item.Sent.TrySetCanceled(_cts.Token);
                item.Owner.Dispose();
            }
            // 等待正在返回的业务命令释放信号量，再结束串口占用。
            await _daqOperation.WaitAsync();
            await CloseDaqInputAsync();
            _daqOperation.Release();
            _daqOperation.Dispose();
            await _calibrationGate.WaitAsync();
            _calibrationGate.Release();
            _calibrationGate.Dispose();
            await _ctoSemaphore.WaitAsync();
            _ctoSemaphore.Release();
            _ctoSemaphore.Dispose();
            _cts.Dispose();
            GlobalStatus.Instance.IsConnected = false;
            GlobalStatus.Instance.IsMonitoring = false;
            _session.Dispose();
        }
    }

    private class XcpStd
    {
        private readonly XcpClient _client;

        public XcpStd(XcpClient client)
        {
            _client = client;
        }
        public Task<Std.ConnectResponse> ConnectAsync(Std.ConnectMode mode = XcpProtocol.Std.ConnectMode.Normal)
        {
            return _client.SendCtoAsync<Std.ConnectCommand, Std.ConnectMode, Std.ConnectResponse>(mode);
        }
        public Task<Std.GetStatusResponse> GetStatusAsync()
        {
            return _client.SendCtoAsync<Std.GetStatusCommand, EmptyParam, Std.GetStatusResponse>(new EmptyParam());
        }
        public Task<bool> DisconnectAsync()
        {
            return _client.SendCtoAsync<Std.DisconnectCommand, EmptyParam, bool>(new EmptyParam());
        }
        public Task<bool> SyncAsync()
        {
            return _client.SendCtoAsync<Std.SyncCommand, EmptyParam, bool>(new EmptyParam());
        }
        public Task<bool> SetMtaAsync(uint addr)
        {
            Std.SetMtaParams p = new()
            {
                IsLittleEndian = _client.DeviceStatus.ConnectRes.IsLittleEndian,
                Extension = 0,
                Address = addr,
            };
            return _client.SendCtoAsync<Std.SetMtaCommand, Std.SetMtaParams, bool>(p);
        }
        /// <summary>
        /// 上传SetMta指定地址的数据
        /// </summary>
        /// <param name="agNumber">数据长度in AG</param>
        /// <returns>数据，长度为AG * agNumber</returns>
        public Task<byte[]> UploadAsync(byte agNumber)
        {
            return _client.SendCtoAsync<Std.UploadCommand, byte, byte[]>(agNumber);
        }
        /// <summary>
        /// 上传指定地址的数据
        /// </summary>
        /// <param name="agNumber">数据长度in AG</param>
        /// <param name="addr">地址</param>
        /// <returns>数据，长度为AG * agNumber</returns>
        public Task<byte[]> ShortUploadAsync(byte agNumber, uint addr)
        {

            Std.ShortUploadParams p = new()
            {
                IsLittleEndian = _client.DeviceStatus.ConnectRes.IsLittleEndian,
                Number = agNumber,
                Extension = 0,
                Address = addr,
            };
            return _client.SendCtoAsync<Std.ShortUploadCommand, Std.ShortUploadParams, byte[]>(p);
        }
        public Task<bool> UserCmdAsync(byte subCmd, byte[] parameters)
        {
            Std.UserCmdParams p = new()
            {
                SubCommand = subCmd,
                Parameters = parameters,
            };
            return _client.SendCtoAsync<Std.UserCmdCommand, Std.UserCmdParams, bool>(p);
        }
    }
    private class XcpCal
    {
        private readonly XcpClient _client;
        public XcpCal(XcpClient client) { _client = client; }
        /// <summary>
        /// 将数据下载至SET_MTA指定的地址。
        /// </summary>
        /// <param name="data">变量Value直接转换的字节数组，小端序</param>
        /// <returns></returns>
        public Task<bool> DownloadAsync(ReadOnlyMemory<byte> data)
        {
            Cal.DownloadParams p = new()
            {
                IsLittleEndian = _client.DeviceStatus.ConnectRes.IsLittleEndian,
                Ag = _client.DeviceStatus.ConnectRes.Granularity,
                Data = data,
            };
            return _client.SendCtoAsync<Cal.DownloadCommand, Cal.DownloadParams, bool>(p);
        }
        public Task<bool> ShortDownloadAsync(uint address, ReadOnlyMemory<byte> data)
        {
            Cal.ShortDownloadParams p = new()
            {
                IsLittleEndian = _client.DeviceStatus.ConnectRes.IsLittleEndian,
                Ag = _client.DeviceStatus.ConnectRes.Granularity,
                Extension = 0,
                Address = address,
                Data = data,
            };
            return _client.SendCtoAsync<Cal.ShortDownloadCommand, Cal.ShortDownloadParams, bool>(p);
        }

    }
    private class XcpDaq
    {
        private readonly XcpClient _client;

        public XcpDaq(XcpClient client)
        {
            _client = client;
        }

        public Task<bool> ClearDaqListAsync(ushort daqList = 0)
        {
            Daq.ClearDaqListParams p = new()
            {
                IsLittleEndian = _client.DeviceStatus.ConnectRes.IsLittleEndian,
                DaqList = daqList,
            };
            return _client.SendCtoAsync<Daq.ClearDaqListCommand, Daq.ClearDaqListParams, bool>(p);
        }
        public Task<bool> FreeDaqAsync()
        {
            return _client.SendCtoAsync<Daq.FreeDaqCommand, EmptyParam, bool>(new EmptyParam());
        }
        /// <summary>
        /// 分配DAQ列表
        /// </summary>
        /// <param name="daqListCount">要分配的DAQ list数量</param>
        /// <returns></returns>
        public Task<bool> AllocDaqAsync(ushort daqListCount = 1)
        {
            Daq.AllocDaqParams p = new()
            {
                IsLittleEndian = _client.DeviceStatus.ConnectRes.IsLittleEndian,
                DaqCount = daqListCount,
            };
            return _client.SendCtoAsync<Daq.AllocDaqCommand, Daq.AllocDaqParams, bool>(p);
        }
        /// <summary>
        /// 分配ODT表数量
        /// </summary>
        /// <param name="daqList">要分配的DAQ list</param>
        /// <param name="odtCount">该DAQ list中要分配的odt表数量</param>
        /// <returns></returns>
        public Task<bool> AllocOdtAsync(ushort daqList = 0, byte odtCount = 1)
        {
            Daq.AllocOdtParams p = new()
            {
                IsLittleEndian = _client.DeviceStatus.ConnectRes.IsLittleEndian,
                DaqList = daqList,
                OdtCount = odtCount,
            };
            return _client.SendCtoAsync<Daq.AllocOdtCommand, Daq.AllocOdtParams, bool>(p);
        }
        /// <summary>
        /// 在指定的DAQ列表的ODT表分配odt entry
        /// </summary>
        /// <param name="odtEntriesCount">要分配的odt entry数量</param>
        /// <param name="daqList">DAQ 编号</param>
        /// <param name="odtNumber">ODT 编号</param>
        /// <returns></returns>
        public Task<bool> AllocOdtEntryAsync(byte odtEntriesCount, ushort daqList = 0, byte odtNumber = 0)
        {
            Daq.AllocOdtEntryParams p = new()
            {
                IsLittleEndian = _client.DeviceStatus.ConnectRes.IsLittleEndian,
                DaqList = daqList,
                OdtNumber = odtNumber,
                OdtEntriesCount = odtEntriesCount
            };
            return _client.SendCtoAsync<Daq.AllocOdtEntryCommand, Daq.AllocOdtEntryParams, bool>(p);
        }
        public Task<bool> SetDaqPtrAsync(ushort daqList, byte odtNum, byte odtEntryNum)
        {
            Daq.SetDaqPtrParams p = new()
            {
                IsLittleEndian = _client.DeviceStatus.ConnectRes.IsLittleEndian,
                DaqListNumber = daqList,
                OdtNumber = odtNum,
                OdtEntryNumber = odtEntryNum,
            };
            return _client.SendCtoAsync<Daq.SetDaqPtrCommand, Daq.SetDaqPtrParams, bool>(p);
        }
        /// <summary>
        /// 写入DAQ ODT信息
        /// </summary>
        /// <param name="sizeOfDaqInAg">DAQ 大小 in AG</param>
        /// <param name="addr">Address</param>
        /// <returns></returns>
        public Task<bool> WriteDaqAsync(byte sizeOfDaqInAg, uint addr)
        {
            Daq.WriteDaqParams p = new()
            {
                IsLittleEndian = _client.DeviceStatus.ConnectRes.IsLittleEndian,
                BitOffset = 0,
                SizeOfDaq = sizeOfDaqInAg,
                Extension = 0,
                Address = addr,
            };
            return _client.SendCtoAsync<Daq.WriteDaqCommand, Daq.WriteDaqParams, bool>(p);
        }

        public Task<bool> SetDaqListModeAsync(ushort daqList = 0, ushort eventChannel = 0, byte prescaler = 1, byte priority = 0)
        {
            Daq.SetDaqListModeParams p = new()
            {
                IsLittleEndian = _client.DeviceStatus.ConnectRes.IsLittleEndian,
                Direction = false,
                Timestamp = true,
                PidOff = false,
                DaqList = daqList,
                EventChannel = eventChannel,
                RatePrescaler = prescaler,
                Priority = priority,
            };
            return _client.SendCtoAsync<Daq.SetDaqListModeCommand, Daq.SetDaqListModeParams, bool>(p);
        }

        /// <summary>
        /// 开始指定的DAQ list
        /// </summary>
        /// <param name="list"></param>
        /// <returns>第一PID</returns>
        public Task<byte> StartDaqListAsync(ushort list = 0)
        {
            Daq.StartStopDaqListParams p = new()
            {
                IsLittleEndian = _client.DeviceStatus.ConnectRes.IsLittleEndian,
                Mode = XcpProtocol.Daq.DaqListMode.Start,
                DaqList = list,
            };
            return _client.SendCtoAsync<Daq.StartStopDaqListCommand, Daq.StartStopDaqListParams, byte>(p);
        }
        public Task<byte> SelectDaqListAsync(ushort list = 0)
        {
            Daq.StartStopDaqListParams p = new()
            {
                IsLittleEndian = _client.DeviceStatus.ConnectRes.IsLittleEndian,
                Mode = XcpProtocol.Daq.DaqListMode.Select,
                DaqList = list,
            };
            return _client.SendCtoAsync<Daq.StartStopDaqListCommand, Daq.StartStopDaqListParams, byte>(p);
        }
        public Task<byte> StopDaqListAsync(ushort list = 0)
        {
            Daq.StartStopDaqListParams p = new()
            {
                IsLittleEndian = _client.DeviceStatus.ConnectRes.IsLittleEndian,
                Mode = XcpProtocol.Daq.DaqListMode.Stop,
                DaqList = list,
            };
            return _client.SendCtoAsync<Daq.StartStopDaqListCommand, Daq.StartStopDaqListParams, byte>(p);
        }

        public Task<Daq.GetDaqListInfoResponse> GetDaqListInfoAsync(ushort list = 0)
        {
            Daq.GetDaqListInfoParams p = new()
            {
                IsLittleEndian = _client.DeviceStatus.ConnectRes.IsLittleEndian,
                DaqList = list,
            };
            return _client.SendCtoAsync<Daq.GetDaqListInfoCommand, Daq.GetDaqListInfoParams, Daq.GetDaqListInfoResponse>(p);
        }

        public Task<bool> StartSynchAsync()
        {
            return _client.SendCtoAsync<Daq.StartStopSynchCommand, Daq.DaqListMode, bool>(XcpProtocol.Daq.DaqListMode.Start);
        }
        public Task<bool> StopSynchAsync()
        {
            return _client.SendCtoAsync<Daq.StartStopSynchCommand, Daq.DaqListMode, bool>(XcpProtocol.Daq.DaqListMode.Stop);
        }
    }
}
