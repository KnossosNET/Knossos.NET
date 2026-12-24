using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Media;
using Knossos.NET.Classes.TouchUI;
using Knossos.NET.ViewModels.TouchUI;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Knossos.NET.Views.TouchUI;

public partial class TouchEditorView : UserControl
{
    private static readonly int[] Levels = [0, 1, 2, 3];
    private static readonly (string Type, string Name)[] ElementTypes =
        [(TouchElement.Bar, "Button bar"), (TouchElement.Button, "Button"), (TouchElement.Radial, "Wheel"), (TouchElement.Joystick, "Joystick")];
    private static readonly IReadOnlyList<TouchKey> Keys = TouchKey.CreateList();
    private bool refreshing;
    private bool saving;
    private TouchEditorViewModel? Editor => DataContext as TouchEditorViewModel;

    public TouchEditorView()
    {
        InitializeComponent();
        LevelPicker.ItemsSource = Levels;
        ViewportPicker.ItemsSource = new[] { "Phone (20:9)", "Landscape (16:9)" };
        ViewportPicker.SelectedIndex = 0;
        PackagePicker.ItemTemplate = ItemLabelTemplate<TouchPackage>(package => package.Name);
        ProfilePicker.ItemTemplate = ItemLabelTemplate<TouchProfileChoice>(choice => choice.Name);
        Preview.ElementPicked += SelectElement;
        Preview.PositionChanged += () => { MarkDirty(); RefreshInspector(); };
        DataContextChanged += (_, _) => Refresh();
        AttachedToVisualTree += (_, _) =>
        {
            if (Editor is { IsDeveloper: false } editor) editor.RefreshProfiles();
            Refresh();
        };
    }

    private void Refresh(string? status = null)
    {
        if (Editor is not { } editor) return;
        refreshing = true;
        PackagePanel.IsVisible = editor.IsDeveloper;
        ProfilesPanel.IsVisible = !editor.IsDeveloper && !editor.IsEditing;
        ProfileNamePanel.IsVisible = !editor.IsDeveloper && editor.IsEditing;
        PreviewHint.IsVisible = editor.IsEditing;
        if (editor.IsDeveloper)
        {
            editor.RefreshPackages();
            PackagePicker.ItemsSource = editor.Packages;
            PackagePicker.SelectedItem = editor.Package;
            PackageHint.IsVisible = editor.Packages.Count == 0;
            SaveModButton.IsEnabled = editor.Package != null;
        }
        else if (editor.IsEditing)
        {
            NameInput.Text = editor.ProfileName;
        }
        else
        {
            ProfilePicker.ItemsSource = editor.Choices;
            ProfilePicker.SelectedItem = editor.Choice;
            EditProfileButton.IsVisible = Guid.TryParseExact(editor.Choice?.Id, "N", out _);
            UseProfileButton.IsEnabled = editor.Choice?.Id != editor.SavedChoice;
        }
        LevelPicker.SelectedIndex = editor.PreviewLevel;
        BuildLayoutFields();
        RefreshInspector();
        UpdatePreview();
        StatusText.Text = status ?? (editor.IsDirty ? "Unsaved changes" : editor.IsDeveloper || editor.IsEditing ? "" :
            editor.Choices.FirstOrDefault(choice => choice.Id == editor.SavedChoice) is { } active
                ? $"In use for this mod · {active.Name}" : "The selected profile is unavailable. Using the automatic layout.");
        StatusText.IsVisible = !string.IsNullOrEmpty(StatusText.Text);
        refreshing = false;
    }

    private void BuildLayoutFields()
    {
        LayoutFields.Children.Clear();
        if (Editor is not { } editor) return;
        if (editor.IsEditing)
        {
            LayoutFields.Children.Add(Field("Initial level", Choice(Levels, editor.Layout.InitialHudMode, level =>
            {
                editor.Layout.InitialHudMode = level;
                LevelPicker.SelectedIndex = level;
                MarkDirty();
            })));
            var add = new WrapPanel();
            foreach (var (type, name) in ElementTypes)
            {
                var button = ActionButton("Add " + name.ToLowerInvariant(), () => { editor.AddElement(type); Refresh(); });
                button.IsEnabled = type != TouchElement.Joystick || editor.Layout.Elements.All(element => element.Type != type);
                add.Children.Add(button);
            }
            LayoutFields.Children.Add(add);
        }
        else
        {
            LayoutFields.Children.Add(Heading($"Initial level · {editor.Layout.InitialHudMode}"));
        }
        var elements = new ComboBox
        {
            ItemsSource = editor.Layout.Elements.ToArray(), PlaceholderText = "Select a control", MinHeight = 44,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            ItemTemplate = ItemLabelTemplate<TouchElement>(element => $"{ElementTypes.First(kind => kind.Type == element.Type).Name} · {element.Id}"),
            SelectedItem = editor.SelectedElement
        };
        AutomationProperties.SetName(elements, "TouchUI control");
        elements.SelectionChanged += (_, _) => SelectElement(elements.SelectedItem as TouchElement);
        LayoutFields.Children.Add(elements);
    }

    private void SelectElement(TouchElement? element)
    {
        if (Editor is not { } editor || ReferenceEquals(element, editor.SelectedElement)) return;
        editor.SelectedElement = element;
        BuildLayoutFields();
        RefreshInspector();
        UpdatePreview();
    }

    private void RefreshInspector(TouchAction? selectedAction = null)
    {
        Inspector.Children.Clear();
        if (Editor is not { SelectedElement: { } element } editor) return;
        Inspector.Children.Add(Field("ID", CreateTextField(element.Id, text => element.Id = text)));
        Inspector.Children.Add(Field("Description", CreateTextField(element.Description, text => element.Description = EmptyToNull(text))));
        Inspector.Children.Add(Visibility(element.Modes, modes => element.Modes = modes ?? [1, 2, 3]));
        var position = element.Position;
        Inspector.Children.Add(Number("Horizontal position (%)", position.X * 100, 0, 100, 1, value => position.X = value / 100));
        Inspector.Children.Add(Number("Vertical position (%)", position.Y * 100, 0, 100, 1, value => position.Y = value / 100));

        var size = element.Size;
        var geometry = new StackPanel { Spacing = 8 };
        if (!element.IsSquare)
        {
            geometry.Children.Add(Number("Width (dp)", size.WidthDp, 0, 4096, 1, value => size.WidthDp = value));
            geometry.Children.Add(Number("Width (%)", size.WidthPercent * 100, 0, 100, 1, value => size.WidthPercent = value / 100));
            geometry.Children.Add(Number("Width offset (dp)", size.WidthOffsetDp, -4096, 4096, 1, value => size.WidthOffsetDp = value));
        }
        geometry.Children.Add(Number("Height (dp)", size.HeightDp, 0, 4096, 1, value => size.HeightDp = value));
        geometry.Children.Add(Number("Height (%)", size.HeightPercent * 100, 0, 100, 1, value => size.HeightPercent = value / 100));
        geometry.Children.Add(Number("Height offset (dp)", size.HeightOffsetDp, -4096, 4096, 1, value => size.HeightOffsetDp = value));
        geometry.Children.Add(Number("Maximum width (dp)", size.MaxWidthDp, 0, 4096, 1, value => size.MaxWidthDp = value));
        geometry.Children.Add(Number("Maximum height (dp)", size.MaxHeightDp, 0, 4096, 1, value => size.MaxHeightDp = value));
        geometry.Children.Add(Number("Left margin (dp)", position.LeftDp, 0, 4096, 1, value => position.LeftDp = value));
        geometry.Children.Add(Number("Top margin (dp)", position.TopDp, 0, 4096, 1, value => position.TopDp = value));
        geometry.Children.Add(Number("Right margin (dp)", position.RightDp, 0, 4096, 1, value => position.RightDp = value));
        geometry.Children.Add(Number("Bottom margin (dp)", position.BottomDp, 0, 4096, 1, value => position.BottomDp = value));
        Inspector.Children.Add(new Expander { Header = "Size and margins", Content = geometry, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch });

        switch (element.Type)
        {
            case TouchElement.Bar:
                Inspector.Children.Add(Field("Alignment", Choice(new[] { "start", "end" }, element.Align, value => { element.Align = value; MarkDirty(); })));
                Inspector.Children.Add(BuildActionList("Bar buttons", element.Buttons, selectedAction, 0, int.MaxValue, true));
                break;
            case TouchElement.Button when element.Action is { } action:
                Inspector.Children.Add(BuildAction(action, true, false, false));
                break;
            case TouchElement.Radial:
                Inspector.Children.Add(Number("Inner radius (%)", element.InnerRadiusRatio * 100, 38, 72, 1, value => element.InnerRadiusRatio = value / 100));
                Inspector.Children.Add(Number("First outer angle (°)", element.FirstOuterActionAngle, -360, 360, 1, value => element.FirstOuterActionAngle = value));
                Inspector.Children.Add(Number("Label scale", element.LabelScale, .7, 1.4, .01, value => element.LabelScale = value));
                Inspector.Children.Add(BuildActionList("Center actions", element.Center, selectedAction, 1, 3));
                Inspector.Children.Add(BuildActionList("Outer actions", element.Outer, selectedAction, 1, int.MaxValue));
                break;
            case TouchElement.Joystick:
                Inspector.Children.Add(Number("Deadzone (%)", element.Deadzone * 100, 0, 50, 1, value => element.Deadzone = value / 100));
                var ringToggle = Check("Outer ring button", element.RingAction != null, enabled =>
                {
                    element.RingAction = enabled ? editor.NewAction() : null;
                    MarkDirty();
                    RefreshInspector();
                });
                ringToggle.IsEnabled = editor.IsEditing;
                Inspector.Children.Add(ringToggle);
                if (element.RingAction is { } ring) Inspector.Children.Add(BuildAction(ring, false, false, false));
                break;
        }
        if (!editor.IsEditing) return;
        var order = new WrapPanel();
        order.Children.Add(ActionButton("Move back", () => { editor.MoveElement(element, -1); Refresh(); }, editor.Layout.Elements.IndexOf(element) > 0));
        order.Children.Add(ActionButton("Move forward", () => { editor.MoveElement(element, 1); Refresh(); }, editor.Layout.Elements.IndexOf(element) < editor.Layout.Elements.Count - 1));
        var remove = ActionButton("Remove control", () => { editor.RemoveElement(element); Refresh(); });
        remove.Classes.Add("danger");
        order.Children.Add(remove);
        Inspector.Children.Add(order);
    }

    private Control BuildActionList(string title, List<TouchAction> actions, TouchAction? preferred, int minimum, int maximum, bool bar = false)
    {
        var editor = Editor!;
        var panel = new StackPanel { Spacing = 8 };
        var current = preferred != null && actions.Contains(preferred) ? preferred : actions.FirstOrDefault();
        var picker = new ComboBox
        {
            ItemsSource = actions.ToArray(), SelectedItem = current, MinHeight = 44,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            PlaceholderText = "No actions", ItemTemplate = ItemLabelTemplate<TouchAction>(action => action.Label ?? "")
        };
        AutomationProperties.SetName(picker, title);
        var detail = new StackPanel { Spacing = 8 };
        void ShowAction(TouchAction? action)
        {
            detail.Children.Clear();
            if (action == null) return;
            detail.Children.Add(BuildAction(action, bar, bar, !bar));
            if (!editor.IsEditing) return;
            var buttons = new WrapPanel();
            var index = actions.IndexOf(action);
            void Move(int direction)
            {
                var next = index + direction;
                (actions[index], actions[next]) = (actions[next], actions[index]);
                MarkDirty();
                RefreshInspector(action);
            }
            buttons.Children.Add(ActionButton("Move earlier", () => Move(-1), index > 0));
            buttons.Children.Add(ActionButton("Move later", () => Move(1), index < actions.Count - 1));
            buttons.Children.Add(ActionButton("Remove action", () => { actions.Remove(action); MarkDirty(); RefreshInspector(); }, actions.Count > minimum));
            detail.Children.Add(buttons);
        }
        picker.SelectionChanged += (_, _) => ShowAction(picker.SelectedItem as TouchAction);
        panel.Children.Add(Heading(title));
        if (actions.Count > 0) panel.Children.Add(picker);
        panel.Children.Add(detail);
        if (editor.IsEditing) panel.Children.Add(ActionButton(bar ? "Add bar button" : "Add action", () =>
        {
            var action = editor.NewAction(bar);
            actions.Add(action);
            MarkDirty();
            RefreshInspector(action);
        }, actions.Count < maximum));
        ShowAction(current);
        return panel;
    }

    private Control BuildAction(TouchAction action, bool keyboard, bool bar, bool radial)
    {
        var editable = Editor?.IsEditing == true;
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Field("Label", CreateTextField(action.Label, value => action.Label = value, multiline: true)));
        panel.Children.Add(Field("Action description", CreateTextField(action.Description, value => action.Description = EmptyToNull(value))));
        if (bar) panel.Children.Add(Field("Button ID", CreateTextField(action.Id, value => action.Id = value)));
        if (radial) panel.Children.Add(Number("Relative weight", action.Weight, .001, 1000, .05, value => action.Weight = value));
        if (keyboard)
        {
            panel.Children.Add(Visibility(action.Modes, modes => action.Modes = modes, allowInherit: true));
            if (bar)
            {
                panel.Children.Add(Number("Button height (dp)", action.HeightDp, 1, 4096, 1, value => action.HeightDp = value));
                panel.Children.Add(Number("Minimum width (dp)", action.MinWidthDp, 0, 4096, 1, value => action.MinWidthDp = value));
            }
            panel.Children.Add(Number("Text size (sp)", action.TextSp, 1, 96, 1, value => action.TextSp = value));
        }
        var chord = new StackPanel { Spacing = 4 };
        panel.Children.Add(chord);
        void DrawChord()
        {
            chord.Children.Clear();
            if (action.Command != null) return;
            chord.Children.Add(Heading("Keys in press order"));
            var keys = new WrapPanel();
            var codes = action.Codes ?? [];
            for (var index = 0; index < codes.Length; index++)
            {
                var captured = index;
                var name = Keys.FirstOrDefault(key => key.Code == codes[captured])?.Name ?? $"Code {codes[captured]}";
                if (!editable)
                {
                    keys.Children.Add(new TextBlock { Text = name, Margin = new Thickness(0, 0, 8, 4) });
                    continue;
                }
                var button = ActionButton(name + " ×", () =>
                {
                    action.Codes = codes.Where((_, ordinal) => ordinal != captured).ToArray();
                    MarkDirty();
                    DrawChord();
                });
                AutomationProperties.SetName(button, "Remove " + name);
                keys.Children.Add(button);
            }
            chord.Children.Add(keys);
            if (!editable) return;
            void AddKey(int code)
            {
                action.Codes = [.. codes, code];
                MarkDirty();
                DrawChord();
            }
            var picker = new ComboBox
            {
                ItemsSource = Keys, ItemTemplate = ItemLabelTemplate<TouchKey>(key => key.Name), PlaceholderText = "Add a key or mouse button",
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, MinHeight = 44
            };
            AutomationProperties.SetName(picker, "Add a key or mouse button");
            picker.SelectionChanged += (_, _) => { if (picker.SelectedItem is TouchKey key) AddKey(key.Code); };
            chord.Children.Add(picker);
            var codeInput = new NumericUpDown { Minimum = 1, Maximum = 2003, Increment = 1, MinHeight = 44 };
            var custom = new StackPanel { Spacing = 4 };
            custom.Children.Add(Field("Code", codeInput));
            var addCode = ActionButton("Add code", () => AddKey((int)codeInput.Value!), false);
            codeInput.ValueChanged += (_, _) => addCode.IsEnabled = codeInput.Value is { } value &&
                value == decimal.Truncate(value) && TouchLayout.IsKeyCode((int)value);
            custom.Children.Add(addCode);
            chord.Children.Add(new Expander { Header = "Enter a bridge code", Content = custom });
        }
        if (keyboard)
        {
            var command = Check("Open or close the Android keyboard", action.Command == "keyboard", enabled =>
            {
                action.Command = enabled ? "keyboard" : null;
                action.Codes ??= [];
                MarkDirty();
                DrawChord();
            });
            command.IsEnabled = editable;
            panel.Children.Insert(2, command);
        }
        DrawChord();
        return panel;
    }

    private Control Visibility(int[]? modes, Action<int[]?> change, bool allowInherit = false)
    {
        var panel = new StackPanel { Spacing = 4, IsEnabled = Editor?.IsEditing == true };
        var minimum = Levels.FirstOrDefault(level => modes?.SequenceEqual(Levels.Skip(level)) == true, -1);
        var options = new[] { "From level 0", "From level 1", "From level 2", "From level 3", "Choose levels" };
        var selected = modes == null && allowInherit ? "Inherit control levels" : options[minimum < 0 ? 4 : minimum];
        if (allowInherit) options = [.. options, "Inherit control levels"];
        var levels = new WrapPanel { IsVisible = selected == options[4] };
        var visible = (modes ?? new[] { 1, 2, 3 }).ToHashSet();
        var boxes = new List<CheckBox>();
        bool selecting = false;
        foreach (var level in Levels)
        {
            var box = Check(level.ToString(), visible.Contains(level), enabled =>
            {
                if (selecting) return;
                if (enabled) visible.Add(level);
                else visible.Remove(level);
                change(visible.Order().ToArray());
                MarkDirty();
            });
            box.Margin = new Thickness(0, 0, 6, 0);
            boxes.Add(box);
            levels.Children.Add(box);
        }
        panel.Children.Add(new TextBlock { Text = "Visible at" });
        panel.Children.Add(Choice(options, selected, option =>
        {
            var index = Array.IndexOf(options, option);
            levels.IsVisible = index == 4;
            var selection = index < 4 ? Levels.Skip(index).ToArray() : index == 4 ? visible.Order().ToArray() : null;
            visible = (selection ?? new[] { 1, 2, 3 }).ToHashSet();
            selecting = true;
            for (var i = 0; i < boxes.Count; i++) boxes[i].IsChecked = visible.Contains(i);
            selecting = false;
            change(selection);
            MarkDirty();
        }));
        panel.Children.Add(levels);
        return panel;
    }

    private void UpdatePreview()
    {
        if (Editor is not { } editor) return;
        Preview.LayoutProfile = editor.Layout;
        Preview.Selected = editor.SelectedElement;
        Preview.Level = editor.PreviewLevel;
        Preview.CanDrag = editor.IsEditing;
        Preview.InvalidateVisual();
    }

    private void MarkDirty()
    {
        if (refreshing || Editor is not { } editor) return;
        editor.IsDirty = true;
        StatusText.Text = "Unsaved changes";
        StatusText.IsVisible = true;
        UpdatePreview();
    }

    private void ResizeEditor(object? sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Width < 740;
        Grid.SetColumn(ControlsPanel, compact ? 0 : 1);
        Grid.SetRow(ControlsPanel, compact ? 1 : 0);
        Grid.SetColumnSpan(ControlsPanel, compact ? 2 : 1);
        Grid.SetColumnSpan(PreviewPanel, compact ? 2 : 1);
    }

    private void LevelChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (refreshing || Editor is not { } editor || LevelPicker.SelectedIndex < 0) return;
        editor.PreviewLevel = LevelPicker.SelectedIndex;
        UpdatePreview();
    }

    private void ViewportChanged(object? sender, SelectionChangedEventArgs e) => Preview?.SetAspect(ViewportPicker.SelectedIndex == 0);

    private void PackageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (refreshing || Editor is not { } editor) return;
        editor.Package = PackagePicker.SelectedItem as TouchPackage;
        SaveModButton.IsEnabled = editor.Package != null;
    }

    private void ProfileChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (refreshing || Editor is not { } editor || ProfilePicker.SelectedItem is not TouchProfileChoice choice) return;
        editor.SelectProfile(choice);
        Refresh();
    }

    private void NameChanged(object? sender, TextChangedEventArgs e)
    {
        if (refreshing || Editor is not { IsDeveloper: false, IsEditing: true } editor || editor.ProfileName == NameInput.Text) return;
        editor.ProfileName = NameInput.Text ?? "";
        MarkDirty();
    }

    private void ApplyClicked(object? sender, RoutedEventArgs e)
    {
        if (Editor is not { } editor) return;
        Refresh(editor.UseChoice() ? null : "Could not save the profile selection.");
    }

    private void CopyClicked(object? sender, RoutedEventArgs e) => EditProfile(true);
    private void EditClicked(object? sender, RoutedEventArgs e) => EditProfile(false);

    private void EditProfile(bool copy)
    {
        if (Editor is not { } editor) return;
        editor.BeginProfileEdit(copy);
        Refresh();
        NameInput.Focus();
    }

    private async void CancelClicked(object? sender, RoutedEventArgs e)
    {
        if (Editor is not { } editor || (editor.IsDirty && !await Confirm("Discard the unsaved changes to this profile?")) || Editor != editor) return;
        editor.CancelProfileEdit();
        Refresh();
    }

    private async void DefaultClicked(object? sender, RoutedEventArgs e) => await StartLayout(false);
    private async void EmptyClicked(object? sender, RoutedEventArgs e) => await StartLayout(true);

    private async Task StartLayout(bool empty)
    {
        if (Editor is not { } editor || (editor.IsDirty && !await Confirm("Replace the unsaved layout?")) || Editor != editor) return;
        editor.StartLayout(empty);
        Refresh();
    }

    private async void SaveClicked(object? sender, RoutedEventArgs e)
    {
        if (saving || Editor is not { } editor) return;
        saving = true;
        try
        {
            if (editor.IsDeveloper)
            {
                if (editor.Package is not { } package) return;
                var moveFrom = editor.ExistingFile;
                if (moveFrom != null && !TouchProfiles.IsSameFile(moveFrom, package.Path) &&
                    !await Confirm($"Move the existing TouchUI layout to {package.Name} as {TouchProfiles.FileName}?")) return;
                if (Editor != editor || editor.Package != package) return;
                editor.SaveModLayout(moveFrom);
                Refresh($"Saved to {package.Name} · data/launcher/{TouchProfiles.FileName}");
            }
            else
            {
                editor.ProfileName = NameInput.Text ?? "";
                editor.SaveProfile();
                Refresh(editor.Choice?.Id == editor.SavedChoice ? null : "Profile saved. Select Use for this mod to apply it here.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            StatusText.Text = ex.Message;
            StatusText.IsVisible = true;
        }
        finally { saving = false; }
    }

    private async Task<bool> Confirm(string text) => await MessageBox.Show(TopLevel.GetTopLevel(this) as Window, text,
        "TouchUI", MessageBox.MessageBoxButtons.YesNo) == MessageBox.MessageBoxResult.Yes;

    private TextBox CreateTextField(string? text, Action<string> change, bool multiline = false)
    {
        var input = new TextBox { Text = text ?? "", IsReadOnly = Editor?.IsEditing != true, MinHeight = 44, AcceptsReturn = multiline, TextWrapping = TextWrapping.Wrap };
        var previous = input.Text;
        input.TextChanged += (_, _) =>
        {
            if (previous == input.Text) return;
            previous = input.Text;
            change(previous ?? "");
            MarkDirty();
        };
        return input;
    }

    private Control Number(string label, double value, double min, double max, double increment, Action<double> change)
    {
        var editor = new NumericUpDown { Minimum = (decimal)min, Maximum = (decimal)max, Value = (decimal)value,
            Increment = (decimal)increment, FormatString = "0.###", MinHeight = 44, IsEnabled = Editor?.IsEditing == true };
        editor.ValueChanged += (_, _) =>
        {
            if (editor.Value is not { } number) return;
            change((double)number);
            MarkDirty();
        };
        return Field(label, editor);
    }

    private static Control Field(string label, Control control)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        AutomationProperties.SetName(control, label);
        Grid.SetColumn(control, 1);
        control.Width = control is TextBox ? 140 : 112;
        row.Children.Add(control);
        return row;
    }

    private static TextBlock Heading(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };

    private static Button ActionButton(string label, Action action, bool enabled = true)
    {
        var button = new Button { Content = label, IsEnabled = enabled, MinHeight = 44, Margin = new Thickness(0, 0, 8, 4) };
        button.Click += (_, _) => action();
        return button;
    }

    private static CheckBox Check(string label, bool value, Action<bool> change)
    {
        var box = new CheckBox { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, IsChecked = value, MinHeight = 44 };
        box.IsCheckedChanged += (_, _) => change(box.IsChecked == true);
        return box;
    }

    private ComboBox Choice<T>(IReadOnlyList<T> values, T selected, Action<T> change) where T : notnull
    {
        var picker = new ComboBox { ItemsSource = values, SelectedItem = selected, MinHeight = 44,
            IsEnabled = Editor?.IsEditing == true, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        picker.SelectionChanged += (_, _) => { if (picker.SelectedItem is T item) change(item); };
        return picker;
    }

    private static FuncDataTemplate<T> ItemLabelTemplate<T>(Func<T, string> text) where T : class => new((item, _) =>
    {
        var block = new TextBlock { Text = item == null ? "" : text(item), TextWrapping = TextWrapping.Wrap };
        if (item is INotifyPropertyChanged observable)
        {
            void Update(object? sender, PropertyChangedEventArgs args) => block.Text = text(item);
            block.AttachedToVisualTree += (_, _) => { block.Text = text(item); observable.PropertyChanged += Update; };
            block.DetachedFromVisualTree += (_, _) => observable.PropertyChanged -= Update;
        }
        return block;
    });

    private static string? EmptyToNull(string text) => string.IsNullOrWhiteSpace(text) ? null : text;
}
