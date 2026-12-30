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
using UniversalHost.Services.Localization;
using UniversalHost.Services.Logging;
using UniversalHost.Services.ProjectFiles;
using UniversalHost.ViewModels;

namespace UniversalHost.Services.Mcp;

public enum McpAccessState { Disabled, Waiting, Connected, Failed }

public sealed partial class DesktopAccess : ReactiveObject
{
    public static DesktopAccess Instance { get; } = new();
    private bool _shutdown;
    [Reactive] private bool _initialized;
    private IObservable<bool> CanToggle => this.WhenAnyValue(x => x.Initialized);
    private Listener? _listener;
    private DesktopOperations? _operations;
    private readonly HashSet<Guid> _sessions = [];
    private bool _enabled;
    public string InstanceId { get; } = $"{Environment.ProcessId}-{Guid.NewGuid():N}";
    [Reactive] private McpAccessState _state = McpAccessState.Disabled;
    [Reactive] private string _status = Strings.Disabled;

    public bool Enabled => _enabled;

    public string ConnectionInfo => JsonSerializer.Serialize(new
    {
        mcpServers = new { UniversalHost = new { type = "stdio",
            command = Path.Combine(AppContext.BaseDirectory,
                OperatingSystem.IsWindows() ? "UniversalHost.Agent.exe" : "UniversalHost.Agent"),
            args = new[] { "--stdio" } } }
    }, new JsonSerializerOptions { WriteIndented = true });

    public async Task InitializeAsync(MainWindowViewModel main)
    {
        _operations = new(main);
        var cleanup = Task.Run(CleanupInstances);
        Loc.Changed += RefreshStatus;
        try
        {
            if (LocalUserFiles.SettingsLoadError is { } error) throw error;
            if (!_shutdown) Apply(LocalUserFiles.Settings.McpEnabled);
        }
        catch (Exception ex)
        {
            SetState(McpAccessState.Failed, Strings.CannotReadAccessSettings + ex.Message);
        }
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
            Audit(OperationSource.Ui, "mcp_cleanup", "failed").Warning(Strings.LogMcpCleanupFailed, ex.Message);
        }
    }

    [ReactiveCommand(CanExecute = nameof(CanToggle))]
    private async Task ToggleAsync()
    {
        LocalUserFiles.Settings.McpEnabled = !Enabled;
        Apply(LocalUserFiles.Settings.McpEnabled);
        try { await LocalUserFiles.SaveSettingsAsync(); }
        catch (Exception ex) { Status += Strings.CannotSaveSettings(ex.Message); }
        Audit(OperationSource.Ui, "mcp_enable", Status).Information(Strings.LogMcpAccessChanged, LocalUserFiles.Settings.McpEnabled);
    }

    internal void Shutdown()
    {
        Loc.Changed -= RefreshStatus;
        _shutdown = true;
        Initialized = false;
        Apply(false);
    }

    private void RefreshStatus()
    {
        Status = State switch
        {
            McpAccessState.Disabled => Strings.Disabled,
            McpAccessState.Waiting => Strings.WaitingForConnection,
            McpAccessState.Connected => Strings.Connected,
            _ => Status
        };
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
        foreach (var id in _sessions) LogDisconnect(id, Strings.AccessDisabledOnDesktop);
        _sessions.Clear();
        this.RaiseAndSetIfChanged(ref _enabled, enable, nameof(Enabled));
        SetState(McpAccessState.Disabled, Strings.Disabled);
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
            SetState(McpAccessState.Waiting, Strings.WaitingForConnection);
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
        SetState(McpAccessState.Failed, Strings.ListenerFailed + ex.Message);
        Audit(OperationSource.Ui, "mcp_listen", "failed").Error(Strings.LogMcpListenFailed, ex.Message);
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
        string reason = Strings.ClientDisconnected;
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
                    pid = Environment.ProcessId, project = ProjectSaveService.Instance.ProjectFilePath, status = State.ToString() });
                await DesktopPipe.WriteAsync(pipe, info, handshake.Token);
                return;
            }
            if (hello.GetProperty("hello").GetInt32() != 1) throw new InvalidDataException(Strings.HandshakeVersionMismatch);
            await DesktopPipe.WriteAsync(pipe, new { instance = InstanceId }, handshake.Token);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                joined = true;
                _sessions.Add(id);
                SetState(McpAccessState.Connected, Strings.Connected);
                Audit(OperationSource.Mcp, "session_connect", "ok").Information(Strings.LogMcpConnected, id);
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
        catch (Exception) when (token.IsCancellationRequested) { reason = Strings.AccessDisabledOnDesktop; }
        catch (EndOfStreamException) { }
        catch (IOException ex) { reason = ex.Message; }
        catch (Exception ex)
        {
            reason = ex.Message;
            Audit(OperationSource.Mcp, "session", "failed").Warning(Strings.LogMcpSessionFailed, reason);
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
                    if (!token.IsCancellationRequested && _sessions.Count == 0) SetState(McpAccessState.Waiting, Strings.WaitingForConnection);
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
        Audit(OperationSource.Mcp, "session_disconnect", "ok").Information(Strings.LogMcpDisconnected, id, reason);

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
