using Avalonia.Threading;
using ReactiveUI;
using ReactiveUI.Binding;
using ReactiveUI.SourceGenerators;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UniversalHost.Local;
using UniversalHost.ViewModels;

namespace UniversalHost.Services;

public enum McpAccessState { Disabled, Waiting, Connected, Failed }

public sealed partial class DesktopAccess : ReactiveObject
{
    public static DesktopAccess Instance { get; } = new();
    private LocalUserFiles.UserSettings _settings = new();
    private bool _shutdown;
    [Reactive] private bool _initialized;
    private IObservable<bool> CanToggle => this.WhenAnyValue(x => x.Initialized);
    private Listener? _listener;
    private DesktopOperations? _operations;
    private readonly HashSet<Guid> _sessions = [];
    private bool _enabled;
    public string InstanceId { get; } = $"{Environment.ProcessId}-{Guid.NewGuid():N}";
    [Reactive] private McpAccessState _state = McpAccessState.Disabled;
    [Reactive] private string _status = "已停用";

    public bool Enabled => _enabled;

    public string ConnectionInfo => JsonSerializer.Serialize(new
    {
        mcpServers = new { UniversalHost = new { type = "stdio",
            command = Path.Combine(AppContext.BaseDirectory, "dependencies", "agent",
                OperatingSystem.IsWindows() ? "UniversalHost.Agent.exe" : "UniversalHost.Agent"),
            args = new[] { "--stdio" } } }
    }, new JsonSerializerOptions { WriteIndented = true });

    public async Task InitializeAsync(MainWindowViewModel main)
    {
        _operations = new(main);
        var cleanup = Task.Run(CleanupInstances);
        try
        {
            _settings = await LocalUserFiles.LoadSettingsAsync();
            if (!_shutdown) Apply(_settings.McpEnabled);
        }
        catch (Exception ex) { SetState(McpAccessState.Failed, "接入设置读取失败：" + ex.Message); }
        Initialized = !_shutdown;
        await cleanup;
    }

    private static void CleanupInstances()
    {
        try
        {
            DesktopInstance.CleanupInstances();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Audit(OperationSource.Ui, "mcp_cleanup", "failed").Warning("清理 MCP 实例记录失败：{Reason}", ex.Message);
        }
    }

    [ReactiveCommand(CanExecute = nameof(CanToggle))]
    private async Task ToggleAsync()
    {
        _settings.McpEnabled = !Enabled;
        Apply(_settings.McpEnabled);
        try { await LocalUserFiles.SaveSettingsAsync(_settings); }
        catch (Exception ex) { Status += "（设置保存失败：" + ex.Message + "）"; }
        Audit(OperationSource.Ui, "mcp_enable", Status).Information("MCP 接入设置变更 {Enabled}", _settings.McpEnabled);
    }

    internal void Shutdown()
    {
        _shutdown = true;
        Initialized = false;
        Apply(false);
    }

    private void SetState(McpAccessState state, string status)
    {
        State = state;
        Status = status;
    }

    private void Apply(bool enable)
    {
        var old = _listener;
        _listener = null;
        old?.Stop();
        foreach (var id in _sessions) LogDisconnect(id, "桌面停用接入");
        _sessions.Clear();
        this.RaiseAndSetIfChanged(ref _enabled, enable, nameof(Enabled));
        SetState(McpAccessState.Disabled, "已停用");
        if (!enable) return;
        DesktopInstance? endpoint = null;
        NamedPipeServerStream? first = null;
        try
        {
            endpoint = DesktopInstance.Create(InstanceId);
            first = OpenPipe(endpoint);
            endpoint.Register();
            var generation = new Listener(endpoint);
            _listener = generation;
            SetState(McpAccessState.Waiting, "等待接入");
            _ = Task.Run(() => ListenAsync(first, generation));
        }
        catch (Exception ex)
        {
            first?.Dispose();
            endpoint?.Unregister();
            endpoint?.RemoveSocket();
            Failed(ex);
        }
    }

    private static NamedPipeServerStream OpenPipe(DesktopInstance endpoint) => new(endpoint.Address, PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private void Failed(Exception ex)
    {
        SetState(McpAccessState.Failed, "监听失败：" + ex.Message);
        Audit(OperationSource.Ui, "mcp_listen", "failed").Error("监听失败 {Reason}", ex.Message);
    }

    private async Task ListenAsync(NamedPipeServerStream pending, Listener generation)
    {
        var token = generation.Token;
        try
        {
            while (true)
            {
                await pending.WaitForConnectionAsync(token);
                token.ThrowIfCancellationRequested();
                var next = OpenPipe(generation.Endpoint);
                _ = ServeAsync(pending, token);
                pending = next;
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_listener != generation) return;
                _listener = null;
                generation.Stop();
                Failed(ex);
            });
        }
        finally
        {
            pending.Dispose();
            generation.Endpoint.RemoveSocket();
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        var id = Guid.NewGuid();
        bool joined = false;
        string reason = "客户端断开";
        using var owned = pipe;
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var stop = token.Register(pipe.Dispose);
        try
        {
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
            handshake.CancelAfter(TimeSpan.FromSeconds(5));
            var hello = await DesktopPipe.ReadAsync(pipe, handshake.Token);
            if (hello.TryGetProperty("describe", out var describe) && describe.GetInt32() == 1)
            {
                var info = await Dispatcher.UIThread.InvokeAsync(() => new { instance = InstanceId,
                    pid = Environment.ProcessId, project = ProjectSaveService.Instance.ProjectFilePath, status = Status });
                await DesktopPipe.WriteAsync(pipe, info, handshake.Token);
                return;
            }
            if (hello.GetProperty("hello").GetInt32() != 1) throw new InvalidDataException("握手版本不匹配");
            await DesktopPipe.WriteAsync(pipe, new { instance = InstanceId }, handshake.Token);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                joined = true;
                _sessions.Add(id);
                SetState(McpAccessState.Connected, "已接入");
                Audit(OperationSource.Mcp, "session_connect", "ok").Information("客户端接入 {SessionId}", id);
            });
            var next = DesktopPipe.ReadAsync(pipe, session.Token);
            while (true)
            {
                var request = await next;
                // 保持一次读取挂起，长操作期间也能及时观察客户端退出。
                next = DesktopPipe.ReadAsync(pipe, session.Token);
                var reply = HandleAsync(request, session.Token);
                if (await Task.WhenAny(next, reply) == next && !next.IsCompletedSuccessfully)
                    await next;
                await DesktopPipe.WriteAsync(pipe, await reply, session.Token);
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { reason = "桌面停用接入"; }
        catch (EndOfStreamException) { }
        catch (IOException ex) { reason = ex.Message; }
        catch (Exception ex)
        {
            reason = ex.Message;
            Audit(OperationSource.Mcp, "session", "failed").Warning("接入异常 {Reason}", reason);
        }
        finally
        {
            session.Cancel();
            if (joined)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!_sessions.Remove(id)) return;
                    LogDisconnect(id, reason);
                    if (!token.IsCancellationRequested && _sessions.Count == 0) SetState(McpAccessState.Waiting, "等待接入");
                });
            }
        }
    }

    private async Task<object> HandleAsync(JsonElement request, CancellationToken token)
    {
        try
        {
            var operation = DesktopOperationNames.Parse(request.GetProperty("operation").GetString()!);
            var parameters = request.GetProperty("parameters");
            var result = await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                token.ThrowIfCancellationRequested();
                return await _operations!.InvokeAsync(operation, parameters, token);
            });
            return new { result };
        }
        catch (Exception ex) { return new { error = ex.Message }; }
    }

    private static void LogDisconnect(Guid id, string reason) =>
        Audit(OperationSource.Mcp, "session_disconnect", "ok").Information("客户端断开 {SessionId} {Reason}", id, reason);

    internal static Serilog.ILogger Audit(OperationSource source, string operation, string outcome) =>
        new OperationContext(source, operation).Result(outcome);

    private sealed class Listener
    {
        private readonly CancellationTokenSource _stop = new();

        public Listener(DesktopInstance endpoint)
        {
            Endpoint = endpoint;
            Token = _stop.Token;
        }

        public DesktopInstance Endpoint { get; }
        public CancellationToken Token { get; }

        public void Stop()
        {
            Endpoint.Unregister();
            _stop.Cancel();
            _stop.Dispose();
            Endpoint.RemoveSocket();
        }
    }
}
