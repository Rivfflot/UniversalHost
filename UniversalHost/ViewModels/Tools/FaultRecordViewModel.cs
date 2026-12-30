using ReactiveUI;
using ReactiveUI.SourceGenerators;
using System;
using System.Linq;
using System.Threading.Tasks;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services;
using UniversalHost.Services.Communication;
using UniversalHost.Services.Logging;
using UniversalHost.Services.ProjectFiles;

namespace UniversalHost.ViewModels.Tools;

public partial class FaultRecordViewModel : ReactiveObject
{

    [Reactive] private double _progressVal = 0;
    [Reactive] private string _stage = Strings.Ready;
    [Reactive] private string _stageTimestamp = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss");

    public FaultRecordViewModel() { }

    [ReactiveCommand]
    private async Task UploadFaultData()
    {
        try
        {
            var path = await UploadAsync();
            NotificationService.Show(Strings.FaultDataUploaded, Strings.RecordSavedTo(path), NotificationType.Success);
            OperationContext.Ui("fault_record_upload", "ok", LogModule.FaultRecord).Information(Strings.LogFaultRecordUploaded, path);
        }
        catch (FaultRecordNotCompletedException ex)
        {
            UpdateStage(Strings.RecordingIncomplete);
            NotificationService.Show(Strings.FaultDataUploadFailed, ex.Message, NotificationType.Warning);
            OperationContext.Ui("fault_record_upload", "failed", LogModule.FaultRecord).Warning(Strings.LogFaultRecordFailed, ex.Message);
        }
        catch (Exception ex)
        {
            UpdateStage(Strings.UploadFailed);
            NotificationService.Show(Strings.FaultDataUploadFailed, ex.Message, NotificationType.Warning);
            OperationContext.Ui("fault_record_upload", "failed", LogModule.FaultRecord).Error(ex, Strings.LogFaultRecordFailed, ex.Message);
        }
    }

    internal async Task<string> UploadAsync()
    {
        var recordProgress = new Progress<double>(v => this.ProgressVal = v);
        var recordStage = new Progress<string>(UpdateStage);
        var images = ProjectSaveService.Instance.Project.Firmware.FirmwareSnapshots;
        uint AddressOf(string name) => (uint)images.SelectMany(image => image.Symbols)
            .First(s => s.Address <= uint.MaxValue && s.Name == name).Address;
        var recordStatus = AddressOf("fault_recorder_state");
        var recordData = AddressOf("recorder_data");
        FaultRecordService faultRecordService = new FaultRecordService(recordStatus, recordData, recordProgress, recordStage);
        return await Task.Run(() => faultRecordService.RunFaultRecordSequence());
    }

    private void UpdateStage(string stage)
    {
        StageTimestamp = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss");
        Stage = stage;
    }
}
