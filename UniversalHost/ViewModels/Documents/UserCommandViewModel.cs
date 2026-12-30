using DynamicData;
using ReactiveUI;
using ReactiveUI.Primitives.Signals;
using ReactiveUI.SourceGenerators;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Threading.Tasks;
using UniversalHost.Models;
using UniversalHost.Models.ProjectConfiguration;
using UniversalHost.Services;
using UniversalHost.Services.Communication;
using UniversalHost.Services.Logging;
using UniversalHost.Services.Mcp;
using UniversalHost.Services.ProjectFiles;
using UniversalHost.ViewModels.Windows;

namespace UniversalHost.ViewModels.Documents;

public record struct UserCommandLayoutSave(
    byte[] DisplayUserCommands,
    bool IsIdVisible,
    bool IsNameVisible
    );

public partial class UserCommandViewModel : ReactiveObject, IDisposable
{
    private readonly CompositeDisposable _disposables = [];
    private readonly SourceList<byte> _keysSourceList = new();
    public ISourceList<byte> KeysSource => _keysSourceList;

    public UserCommandLayoutSave Save => new(_keysSourceList.Items.ToArray(), IsIdVisible, IsNameVisible);
    // 绑定到 DataGrid 的数据源
    private readonly ReadOnlyObservableCollection<UserCommand> _displayUserCommands;
    public ReadOnlyObservableCollection<UserCommand> DisplayUserCommands => _displayUserCommands;

    [Reactive] private UserCommand? _selectedUserCommand;
    [Reactive] private bool _isIdVisible;
    [Reactive] private bool _isNameVisible;

    // 保存和恢复布局使用 Document Id
    public readonly string Id;

    public UserCommandViewModel(string id) : this(id, new UserCommandLayoutSave([], true, true)) { }
    // 恢复布局时调用的构造函数
    public UserCommandViewModel(string id, UserCommandLayoutSave save)
    {
        Id = id;

        _isIdVisible = save.IsIdVisible;
        _isNameVisible = save.IsNameVisible;
        _keysSourceList.AddRange(save.DisplayUserCommands);
        _keysSourceList.Connect()
                .Transform(key =>
                    ProjectSaveService.Instance.Settings.UserCommandConfig.UserCommands
                        .Lookup(key)
                        .Value)
                .WitnessOn(RxSchedulers.MainThreadScheduler)
                .Bind(out _displayUserCommands)
                .Subscribe()
                .DisposeWith(_disposables);
    }
    public bool Contains(byte commandId)
    {
        return KeysSource.Items.Contains(commandId);
    }
    public void AddOrRemove(byte commandId)
    {
        // 1. 如果已经存在，说明用户是在“取消勾选”，应当将其移除
        if (KeysSource.Items.Contains(commandId))
        {
            KeysSource.Remove(commandId);
        }
        // 2. 如果不存在，说明用户是在“勾选”，应当将其添加
        else
        {
            KeysSource.Add(commandId);
        }
    }
    [ReactiveCommand]
    private async Task ExecuteUserCommand(UserCommand command)
    {
        try
        {
            await DesktopOperations.ExecuteUserCommandAsync(command, OperationSource.Ui);
            OperationContext.Ui("user_command_execute", "ok", LogModule.Xcp).Information(Strings.LogCommandExecuted, command.Id);
            NotificationService.Show(Strings.CommandSent, Strings.ExecutedSuccessfully(command.Id, command.Name), NotificationType.Success);
        }
        catch (Exception ex)
        {
            OperationContext.Ui("user_command_execute", "failed", LogModule.Xcp).Warning(Strings.LogCommandFailed, ex.Message);
            NotificationService.Show(Strings.CommandFailed, ex.Message, NotificationType.Error);
        }
    }
    [ReactiveCommand]
    private async Task OpenAddDisplaySymbolWindow()
    {
        SelectWindowViewModel.Instance.UpdateDocumentId(Id);
        UniversalHost.Views.Windows.SelectSymbolWindow.Window.Show();
        UniversalHost.Views.Windows.SelectSymbolWindow.Window.Activate();
    }
    /// <summary>
    /// 手动删除选中指令的按钮命令
    /// </summary>
    [ReactiveCommand]
    private void RemoveSelectedCommand()
    {
        if (_selectedUserCommand == null) return;

        _keysSourceList.Remove(_selectedUserCommand.Id);
        _selectedUserCommand = null;
    }
    [ReactiveCommand]
    void ClearSelectedCommands()
    {
        _keysSourceList.Clear();
    }
    public void Dispose()
    {
        _keysSourceList.Dispose();
        _disposables.Dispose();
    }
}
