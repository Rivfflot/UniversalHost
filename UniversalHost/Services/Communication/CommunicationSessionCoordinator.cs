using Avalonia.Threading;
using System;
using System.Threading;
using UniversalHost.Models;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services.Communication.Serial;
using UniversalHost.Services.ProjectFiles;

namespace UniversalHost.Services.Communication;

/// <summary>业务层原子占用会话，包含准备、连接、取消和资源清理阶段。</summary>
internal static class CommunicationSessionCoordinator
{
    private static readonly Lock Gate = new();
    private static SessionLease? _xcp;
    private static SessionLease? _iap;

    private static long _connectionGeneration;
    internal static long ConnectionGeneration => Interlocked.Read(ref _connectionGeneration);

    public static IDisposable AcquireXcp(CommunicationMode mode, SerialConnectionOptions? serial)
    {
        lock (Gate)
        {
            if (_iap?.Mode == CommunicationMode.Serial)
                throw new InvalidOperationException(Strings.WaitForTheSerialIAPSession);
            if (_xcp != null)
                throw new InvalidOperationException(Strings.XcpConnectionBusy);
            if (mode == CommunicationMode.Serial && serial?.DuplexMode != SerialDuplexMode.FullDuplex)
                throw new InvalidOperationException(Strings.HalfDuplexSupportsIAPOnlyCheck);
            var lease = new SessionLease(mode, isXcp: true);
            _xcp = lease;
            Interlocked.Increment(ref _connectionGeneration);
            PublishStatus();
            return lease;
        }
    }

    public static IDisposable AcquireIap(CommunicationMode mode)
    {
        lock (Gate)
        {
            if (_iap != null)
                throw new InvalidOperationException(Strings.WaitForTheCurrentIAPSession);
            if (mode == CommunicationMode.Serial && _xcp != null)
                throw new InvalidOperationException(Strings.DisconnectXCPBeforeStartingSerialIAP);
            var lease = new SessionLease(mode, isXcp: false);
            _iap = lease;
            PublishStatus();
            return lease;
        }
    }

    private static void PublishStatus()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(PublishStatus);
            return;
        }
        lock (Gate)
        {
            GlobalStatus.Instance.IsXcpSessionActive = _xcp != null;
            GlobalStatus.Instance.IsIapRunning = _iap != null;
            GlobalStatus.Instance.IsSerialIapActive = _iap?.Mode == CommunicationMode.Serial;
        }
    }

    private sealed class SessionLease(CommunicationMode mode, bool isXcp) : IDisposable
    {
        public CommunicationMode Mode { get; } = mode;
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            lock (Gate)
            {
                if (isXcp && ReferenceEquals(_xcp, this))
                    _xcp = null;
                if (!isXcp && ReferenceEquals(_iap, this))
                    _iap = null;
                PublishStatus();
            }
        }
    }
}
