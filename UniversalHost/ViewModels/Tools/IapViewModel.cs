using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ReactiveUI;
using ReactiveUI.Binding;
using ReactiveUI.Primitives;
using ReactiveUI.SourceGenerators;
using System;
using System.Threading;
using System.Threading.Tasks;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services;
using UniversalHost.Services.Communication;
using UniversalHost.Services.Logging;
using UniversalHost.Services.Mcp;
using UniversalHost.Services.ProjectFiles;

namespace UniversalHost.ViewModels.Tools
{
    public partial class IapViewModel : ReactiveObject
    {
        internal sealed record TaskStatus(string Outcome, bool IsRunning, double IapProgressBar, string CurrentStage);

        internal TaskStatus GetStatus() => new(Outcome, IsRunning, IapProgressBar, CurrentStage);

        private string Outcome { get; set; } = "idle";
        private CancellationTokenSource? _iapCancellation;

        [Reactive] private double _iapProgressBar;
        [Reactive] private string _currentStage = Strings.Ready;
        [Reactive] private string _stageTimestamp = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss");
        [Reactive] private bool _isRunning;
        public ReactiveCommand<Window, RxVoid> SelectIapFileCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> StartIapCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> CancelIapCommand { get; }
        public IapViewModel()
        {

            IapProgressBar = 0;

            StartIapCommand = ReactiveCommand.CreateFromTask(() => StartIapAsync(OperationSource.Ui),
                GlobalStatus.Instance.WhenAnyValue(x => x.IsIapRunning).Select(running => !running));
            CancelIapCommand = ReactiveCommand.Create(() => Cancel(OperationSource.Ui),
                this.WhenAnyValue(x => x.IsRunning));
            SelectIapFileCommand = ReactiveCommand.CreateFromTask<Window>(SelectIapFileAsync);
        }
        private async Task SelectIapFileAsync(Window window)
        {
            var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Strings.ChooseIAPFile,
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new(Strings.BINFiles) { Patterns = ["*.bin"] },
                    new(Strings.AllFiles) { Patterns = ["*"] }
                ]
            });

            if (files is { Count: > 0 })
            {
                ProjectSaveService.Instance.Settings.IapConfig.IapFilePath =
                    ProjectFilePathService.ToStoredPath(files[0].Path.LocalPath, ProjectSaveService.Instance.ProjectFilePath);
            }
        }
        internal void Cancel(OperationSource source)
        {
            if (_iapCancellation == null || _iapCancellation.IsCancellationRequested) return;
            _iapCancellation.Cancel();
            DesktopAccess.Audit(source, "iap_cancel", "ok").Information(Strings.LogUpgradeCancelRequested);
        }

        internal async Task StartIapAsync(OperationSource source, string? path = null)
        {
            if (IsRunning) throw new InvalidOperationException(Strings.UpdateAlreadyRunning);
            if (source == OperationSource.Mcp && !ProjectSaveService.Instance.Settings.McpPermissions.StartIap)
                throw new InvalidOperationException(Strings.PermissionRequiredAllowFirmwareUpdates);
            if (path != null)
                ProjectSaveService.Instance.Settings.IapConfig.IapFilePath =
                    ProjectFilePathService.ToStoredPath(path, ProjectSaveService.Instance.ProjectFilePath);
            Outcome = "running";
            UpdateStage(Strings.PreparingUpdate);
            IapProgressBar = 0;
            using var cancellation = new CancellationTokenSource();
            _iapCancellation = cancellation;
            IsRunning = true;
            Exception? failure = null;

            try
            {
                var iapProgress = new Progress<double>(value =>
                {
                    if (ReferenceEquals(_iapCancellation, cancellation)) IapProgressBar = value;
                });
                var stageProgress = new Progress<string>(value =>
                {
                    if (ReferenceEquals(_iapCancellation, cancellation)) UpdateStage(value);
                });
                DesktopAccess.Audit(source, "iap_start", "started").Information(Strings.LogUpgradeStarted);
                var iapCommService = new IapService(iapProgress, stageProgress, ProjectSaveService.Instance.Settings);
                await iapCommService.RunIapSequenceAsync(cancellation.Token);
                UpdateStage(Strings.UpdateComplete);
                IapProgressBar = 100;
                Outcome = "completed";
            }
            catch (OperationCanceledException ex)
            {
                UpdateStage(Strings.UpdateCancelled);
                IapProgressBar = 0;
                NotificationService.Show(Strings.FirmwareUpdateCancelled, ex.Message, NotificationType.Info);
                Outcome = "cancelled";
            }
            catch (Exception ex)
            {
                failure = ex;
                UpdateStage(Strings.UpdateStopped);
                IapProgressBar = 0;
                NotificationService.Show(Strings.FirmwareUpdateStopped, ex.Message, NotificationType.Error);
                Outcome = "failed";
                var message = ex.Message;
                UpdateStage(message);
            }
            finally
            {
                DesktopAccess.Audit(source, "iap_start", Outcome).Information(failure, Strings.LogUpgradeFinished, CurrentStage);
                _iapCancellation = null;
                IsRunning = false;
            }
        }

        private void UpdateStage(string stage)
        {
            StageTimestamp = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss");
            CurrentStage = stage;
        }
    }
}
