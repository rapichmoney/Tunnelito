using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Tunnelito;

internal sealed class RunningExePicker : ThemedWindow
{
    internal string[] SelectedPaths { get; private set; } = [];

    internal RunningExePicker(IEnumerable<string> existing)
    {
        Title = "Добавить EXE";
        Width = 620;
        Height = 470;
        MinWidth = 460;
        MinHeight = 340;
        ShowInTaskbar = false;

        var excluded = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var search = new TextBox { Margin = new Thickness(0, 5, 0, 12) };
        AutomationProperties.SetName(search, "Поиск по имени или пути EXE");
        var list = new ListBox { SelectionMode = SelectionMode.Extended };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var empty = new TextBlock { Margin = new Thickness(8), IsHitTestVisible = false };
        var add = new Button { Content = "Добавить выбранные", IsDefault = true, IsEnabled = false };
        var browse = new Button { Content = "Выбрать файл…", Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        var header = new StackPanel();
        header.Children.Add(new Label { Content = "Поиск по имени или пути EXE", Target = search });
        header.Children.Add(search);
        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(browse);
        buttons.Children.Add(add);
        buttons.Children.Add(cancel);
        var results = new Grid();
        results.Children.Add(list);
        results.Children.Add(empty);
        var root = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(buttons);
        root.Children.Add(results);
        Content = root;

        string[] paths = [];
        bool loading = true;
        void Filter()
        {
            string query = search.Text.Trim();
            list.Items.Clear();
            foreach (string path in paths.Where(p => p.Contains(query, StringComparison.OrdinalIgnoreCase)))
            {
                var cell = new StackPanel { ToolTip = path };
                cell.Children.Add(new TextBlock { Text = Path.GetFileName(path), FontWeight = FontWeights.SemiBold });
                cell.Children.Add(new TextBlock { Text = path, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
                list.Items.Add(new ListBoxItem { Content = cell, Tag = path, HorizontalContentAlignment = HorizontalAlignment.Stretch });
            }
            empty.Text = loading ? "Загрузка списка приложений…" :
                list.Items.Count != 0 ? "" : query.Length != 0 ? "Совпадений нет." : "Нет доступных запущенных EXE.";
        }

        void Accept(string[] selected)
        {
            if (selected.Length == 0) return;
            SelectedPaths = selected;
            DialogResult = true;
        }
        void AddSelection() => Accept(list.SelectedItems.Cast<ListBoxItem>().Select(item => (string)item.Tag).ToArray());
        list.SelectionChanged += (_, _) => add.IsEnabled = list.SelectedItems.Count != 0;
        list.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(list, source) is ListBoxItem) AddSelection();
        };
        search.TextChanged += (_, _) => Filter();
        add.Click += (_, _) => AddSelection();
        browse.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "Приложение Windows (*.exe)|*.exe", CheckFileExists = true, Multiselect = true };
            if (dialog.ShowDialog(this) == true) Accept(dialog.FileNames);
        };
        Filter();
        Loaded += async (_, _) =>
        {
            search.Focus();
            try { paths = await Task.Run(() => RunningPaths(excluded)); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                empty.Text = "Не удалось получить список приложений.";
                return;
            }
            if (!IsVisible) return;
            loading = false;
            Filter();
        };
    }

    static string[] RunningPaths(HashSet<string> excluded)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is string path &&
                        Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
                        !excluded.Contains(path) && File.Exists(path)) paths.Add(path);
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // Protected processes and processes that exited during enumeration.
                }
            }
        }
        return paths.OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
