using System.IO.Pipes;
using System.Text.Json;
using ModelContextProtocol;
using UniversalHost.Local;

namespace UniversalHost.Agent;

internal sealed class DesktopConnection : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1);
    private NamedPipeClientStream? _pipe;
    private DesktopInstance? _connected;
    private string? _selected;

    public static async Task<string[]> DiscoverAsync(CancellationToken ct) =>
        (await DiscoverEndpointsAsync(ct)).Select(endpoint => endpoint.Id).ToArray();

    private static async Task<DesktopInstance[]> DiscoverEndpointsAsync(CancellationToken ct)
    {
        var probes = DesktopInstance.ReadAll().Select(async endpoint =>
        {
            if (endpoint.RemoveIfExited()) return null;
            try
            {
                await DescribeAsync(endpoint, ct);
                return endpoint;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is
                IOException or InvalidDataException or TimeoutException or OperationCanceledException or UnauthorizedAccessException or JsonException)
            {
                endpoint.RemoveIfExited();
                return null;
            }
        });
        return (await Task.WhenAll(probes)).OfType<DesktopInstance>()
            .DistinctBy(endpoint => endpoint.Id).OrderBy(endpoint => endpoint.Id, StringComparer.Ordinal).ToArray();
    }

    public static async Task<JsonElement> InspectAsync(string instance, CancellationToken ct)
    {
        var endpoint = Find(instance);
        return await DescribeAsync(endpoint, ct);
    }

    private static DesktopInstance Find(string instance) =>
        DesktopInstance.ReadAll().FirstOrDefault(endpoint => endpoint.Id == instance && !endpoint.RemoveIfExited())
        ?? throw new McpException("实例已关闭或停用，请重新选择");

    private static NamedPipeClientStream OpenPipe(DesktopInstance endpoint) => new(".", endpoint.Address,
        PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private static async Task<JsonElement> HandshakeAsync(NamedPipeClientStream pipe, DesktopInstance endpoint,
        object request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        await pipe.ConnectAsync(timeout.Token);
        await DesktopPipe.WriteAsync(pipe, request, timeout.Token);
        var response = await DesktopPipe.ReadAsync(pipe, timeout.Token);
        if (response.ValueKind != JsonValueKind.Object || !response.TryGetProperty("instance", out var id)
            || id.ValueKind != JsonValueKind.String || id.GetString() != endpoint.Id)
            throw new IOException("实例握手失败");
        return response;
    }

    private static async Task<JsonElement> DescribeAsync(DesktopInstance endpoint, CancellationToken ct)
    {
        using var pipe = OpenPipe(endpoint);
        return await HandshakeAsync(pipe, endpoint, new { describe = 1 }, ct);
    }

    private async Task ConnectAsync(DesktopInstance endpoint, CancellationToken ct)
    {
        var pipe = OpenPipe(endpoint);
        try
        {
            await HandshakeAsync(pipe, endpoint, new { hello = 1 }, ct);
            _pipe?.Dispose();
            _pipe = pipe;
            _connected = endpoint;
            _selected = endpoint.Id;
        }
        catch { pipe.Dispose(); throw; }
    }

    public async Task<JsonElement> SelectAsync(string instance, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await ConnectAsync(Find(instance), ct);
            return JsonSerializer.SerializeToElement(new { instance });
        }
        finally { _gate.Release(); }
    }

    public async Task<JsonElement> CallAsync(DesktopOperation operation, object parameters, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_connected != null && !File.Exists(_connected.RecordPath)) DropConnection();
            if (_pipe == null && _selected != null)
                await ConnectAsync(Find(_selected), ct);
            if (_pipe == null)
            {
                var choices = await DiscoverEndpointsAsync(ct);
                if (choices.Length != 1) return JsonSerializer.SerializeToElement(new { status = "select_instance",
                    instances = choices.Select(endpoint => endpoint.Id).ToArray() });
                await ConnectAsync(choices[0], ct);
            }
            await DesktopPipe.WriteAsync(_pipe!, new { operation = DesktopOperationNames.Name(operation), parameters }, ct);
            var response = await DesktopPipe.ReadAsync(_pipe!, ct);
            if (response.TryGetProperty("error", out var error)) throw new McpException(error.GetString() ?? "请求失败");
            return response.GetProperty("result");
        }
        catch (Exception ex) when (ex is not McpException)
        {
            DropConnection();
            if (ex is OperationCanceledException && ct.IsCancellationRequested) throw;
            throw new McpException("桌面会话中断：" + ex.Message);
        }
        finally { _gate.Release(); }
    }

    private void DropConnection()
    {
        _pipe?.Dispose();
        _pipe = null;
        _connected = null;
    }

    public void Dispose() => DropConnection();
}
