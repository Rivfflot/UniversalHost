using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Recycling;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.ReactiveUI.Controls;
using Dock.Model.Core;
using Dock.Model.Core.Events;
using System.ComponentModel;
using System.Reactive.Disposables;
using ReactiveUI;
using ReactiveUI.Avalonia;
using ReactiveUI.Primitives;
using UniversalHost.Local;
using UniversalHost.Services;
using UniversalHost.Services.Localization;
using UniversalHost.ViewModels;
using UniversalHost.ViewModels.Windows;
using UniversalHost.Views.Windows;
#if DEBUG
using Avalonia.Data;
#endif

namespace UniversalHost.Views
{
    public partial class MainWindow : ReactiveWindow<MainWindowViewModel>
    {
        public static FuncValueConverter<object, bool> CanRenameDockable { get; } =
            new(item => item is IDockable dockable && MainWindowViewModel.CanRename(dockable));

        public static FuncValueConverter<object, bool> IsWorkspaceTab { get; } =
            new(item => item is DocumentDock);

        public static FuncMultiValueConverter<object, WindowMove?> WindowMoveParameter { get; } =
            new(values => values is [IDockable window, DocumentDock target] && window.Owner != target
                ? new WindowMove(window, target) : null);

        private static readonly Geometry MaximizeIcon = Geometry.Parse("M1,1 H11 V11 H1 Z");
        private static readonly Geometry RestoreIcon = Geometry.Parse("M1,4 H8 V11 H1 Z M4,4 V1 H11 V8 H8");

        public MainWindow()
        {
            InitializeComponent();
            var cache = new ControlRecycling();
            ControlRecyclingDataTemplate.SetControlRecycling(WorkspaceDock, cache);
            UpdateMaximizeButton();
            UpdateLanguageSelection(LocalUserFiles.Settings.Language);
            MainMenu.AddHandler(PointerPressedEvent, OnWindowDragPressed, RoutingStrategies.Tunnel);
            AddHandler(PointerReleasedEvent, OpenMdiContextMenu, RoutingStrategies.Tunnel);

#if DEBUG
            // 调试菜单在代码中创建，避免 Release XAML 引用已被条件编译移除的命令。
            var randomDataMenuItem = new MenuItem
            {
                Header = "Bits",
                HeaderTemplate = (Avalonia.Controls.Templates.IDataTemplate)Application.Current!.FindResource("Toolbar.Bits")!,
                Classes = { "path-icon" },
                Cursor = new Cursor(StandardCursorType.Hand),
                Padding = new Thickness(0)
            };
            DockPanel.SetDock(randomDataMenuItem, Avalonia.Controls.Dock.Right);
            ToolTip.SetTip(randomDataMenuItem, Strings.Test);
            ToolTip.SetShowOnDisabled(randomDataMenuItem, true);
            randomDataMenuItem.Bind(MenuItem.CommandProperty,
                new Binding(nameof(MainWindowViewModel.ToggleRandomDataCommand)));
            MainMenu.Items.Add(randomDataMenuItem);
#endif

            this.WhenActivated(disposables =>
            {
                // 服务会自动管理这个窗口的通知生命周期
                NotificationService.Register(this);

                if (DataContext is not MainWindowViewModel vm) return;

                // Dock 的控件复用缓存独立于可视树。仅在关闭时移除，跨页移动继续复用。
                void OnClosed(object? sender, DockableClosedEventArgs e)
                {
                    if (e.Dockable is DocumentDock tab)
                        foreach (var child in tab.VisibleDockables ?? [])
                            cache.Remove(child);
                    if (e.Dockable != null) cache.Remove(e.Dockable);
                }
                void OnLayoutChanging(object? sender, PropertyChangingEventArgs e)
                {
                    if (e.PropertyName == nameof(vm.Layout)) cache.Clear();
                }
                vm.Factory.DockableClosed += OnClosed;
                vm.PropertyChanging += OnLayoutChanging;
                disposables.Add(Disposable.Create(() =>
                {
                    vm.Factory.DockableClosed -= OnClosed;
                    vm.PropertyChanging -= OnLayoutChanging;
                    cache.Clear();
                }));

                disposables.Add(vm.ShowDocumentationWindow.RegisterHandler(interaction =>
                {
                    var window = new DocumentationWindow(interaction.Input);
                    WindowScreenSizing.FitAndCenter(window, this);
                    window.Show(this);
                    interaction.SetOutput(RxVoid.Default);
                }));

                disposables.Add(vm.ShowRenameDialog.RegisterHandler(async interaction =>
                {
                    string oldName = interaction.Input;

                    var renameVm = new RenameWindowViewModel(oldName);
                    var renameWindow = new RenameWindow { DataContext = renameVm };
                    string? result = await renameWindow.ShowDialog<string?>(this);

                    interaction.SetOutput(result);
                }));
            });
        }

        private void UpdateLanguageSelection(string language)
        {
            ChineseLanguage.Classes.Set("current-language", language == "zh-CN");
            EnglishLanguage.Classes.Set("current-language", language == "en-US");
            SystemLanguage.Classes.Set("current-language", language is not ("zh-CN" or "en-US"));
        }

        private async void OnLanguageClick(object? sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem { Tag: string language }) return;
            Loc.Apply(language);
            UpdateLanguageSelection(language);
            UpdateMaximizeButton();
            LocalUserFiles.Settings.Language = language;
            try { await LocalUserFiles.SaveSettingsAsync(); }
            catch (System.Exception ex)
            {
                NotificationService.Show(Strings.SaveLanguageFailed, ex.Message, NotificationType.Warning);
            }
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == WindowStateProperty && MaximizeGlyph is not null)
                UpdateMaximizeButton();
        }

        private void UpdateMaximizeButton()
        {
            bool maximized = WindowState == WindowState.Maximized;
            string label = maximized ? Strings.Restore : Strings.Maximize;
            MaximizeGlyph.Data = maximized ? RestoreIcon : MaximizeIcon;
            ToolTip.SetTip(MaximizeButton, label);
            Avalonia.Automation.AutomationProperties.SetName(MaximizeButton, label);
        }

        private void OnWindowDragPressed(object? sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
                e.Source is Visual source && source.FindAncestorOfType<MenuItem>(includeSelf: true) is not null) return;

            if (e.ClickCount == 2)
                ToggleMaximized();
            else
                BeginMoveDrag(e);

            e.Handled = true;
        }

        private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void OnMaximizeClick(object? sender, RoutedEventArgs e) => ToggleMaximized();

        private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

        private void ToggleMaximized() => WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

        private void OpenMdiContextMenu(object? sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Right ||
                e.Source is not Visual source || source.FindAncestorOfType<MdiDocumentWindow>(includeSelf: true) != null ||
                source.FindAncestorOfType<MdiDocumentControl>(includeSelf: true) is not { } workspace) return;

            // 空标签页显示占位内容，布局面板要等第一个窗口加入后才会生成。
            Control surface = source.FindAncestorOfType<MdiLayoutPanel>(includeSelf: true) ?? (Control)workspace;
            var position = e.GetPosition(surface);
            if (!new Rect(surface.Bounds.Size).Contains(position)) return;

            var menu = (ContextMenu)Resources["MdiWorkspaceContextMenu"]!;
            menu.Tag = position;
            menu.Open(surface);
            e.Handled = true;
        }
    }
}
