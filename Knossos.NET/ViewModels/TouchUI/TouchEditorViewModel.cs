using Knossos.NET.Classes.Mods;
using Knossos.NET.Classes.TouchUI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Knossos.NET.ViewModels.TouchUI;

public sealed class TouchEditorViewModel : ViewModelBase
{
    private readonly Mod mod;
    internal bool IsDeveloper { get; }
    internal bool IsEditing { get; private set; }
    internal bool IsDirty { get; set; }
    internal TouchLayout Layout { get; private set; }
    internal TouchElement? SelectedElement { get; set; }
    internal int PreviewLevel { get; set; }
    internal string ProfileName { get; set; } = "";
    internal string? SavedChoice
    {
        get
        {
            var id = Knossos.globalSettings.GetTouchProfile(mod.id);
            return TouchProfiles.IsDlcChoice(id) && !Choices.Any(choice => choice.Id == id) ? TouchProfiles.BuiltIn : id;
        }
    }
    internal TouchProfileChoice? Choice { get; private set; }
    internal IReadOnlyList<TouchProfileChoice> Choices { get; private set; } = [];
    internal IReadOnlyList<TouchPackage> Packages { get; private set; } = [];
    internal TouchPackage? Package { get; set; }
    internal string? ExistingFile { get; private set; }

    internal TouchEditorViewModel(Mod mod, bool developer)
    {
        this.mod = mod;
        IsDeveloper = developer;
        IsEditing = developer;
        Layout = TouchLayout.CreateDefault();
        if (developer)
        {
            RefreshPackages();
            SetLayout(TouchProfiles.ReadModLayout(mod) ?? Layout);
        }
        else
        {
            RefreshProfiles();
        }
    }

    internal void RefreshProfiles()
    {
        Choices = TouchProfiles.GetChoices(mod);
        if (IsEditing) return;
        var selected = Choice == null ? SavedChoice : Choice.Id;
        SelectProfile(Choices.FirstOrDefault(choice => choice.Id == selected)
            ?? Choices.FirstOrDefault(choice => choice.Id == SavedChoice) ?? Choices[0]);
    }

    internal void RefreshPackages()
    {
        Packages = TouchProfiles.GetPackages(mod);
        ExistingFile = TouchProfiles.FindModFiles(mod).FirstOrDefault();
        Package = Packages.FirstOrDefault(package => package == Package)
            ?? Packages.FirstOrDefault(package => TouchProfiles.IsSameFile(package.Path, ExistingFile) ||
                TouchProfiles.IsSameFile(Path.Combine(Path.GetDirectoryName(package.Path)!, "touch_ui.json"), ExistingFile))
            ?? Packages.FirstOrDefault();
    }

    internal void SelectProfile(TouchProfileChoice choice)
    {
        Choice = choice;
        IsEditing = false;
        SetLayout(TouchProfiles.ReadChoice(mod, choice));
    }

    internal void BeginProfileEdit(bool copy)
    {
        IsEditing = true;
        ProfileName = copy ? "" : Choice?.Name ?? "";
        if (copy) editingId = null;
        else editingId = Choice?.Id;
        IsDirty = copy;
    }

    private string? editingId;

    internal void CancelProfileEdit()
    {
        IsEditing = false;
        RefreshProfiles();
    }

    internal bool UseChoice() => Choice != null && TouchProfiles.TryUseChoice(mod, Choice);

    internal void SaveProfile()
    {
        var id = TouchProfiles.SaveUserLayout(editingId, ProfileName, Layout);
        Choices = TouchProfiles.GetChoices(mod);
        SelectProfile(Choices.First(choice => choice.Id == id));
    }

    internal void SaveModLayout(string? moveFrom)
    {
        if (Package == null) return;
        TouchProfiles.SaveModLayout(mod, Package, moveFrom, Layout);
        ExistingFile = Package.Path;
        IsDirty = false;
    }

    internal void StartLayout(bool empty)
    {
        SetLayout(empty ? new TouchLayout() : TouchLayout.CreateDefault());
        IsDirty = true;
    }

    private void SetLayout(TouchLayout layout)
    {
        Layout = layout;
        PreviewLevel = layout.InitialHudMode;
        SelectedElement = null;
        IsDirty = false;
    }

    internal void AddElement(string type)
    {
        var isSquare = type is TouchElement.Radial or TouchElement.Joystick;
        var element = new TouchElement
        {
            Id = NewId(type), Type = type,
            Position = new() { X = .5, Y = .5 },
            Size = isSquare ? new() { HeightPercent = .35 } : new() { HeightDp = 32, WidthDp = type == TouchElement.Bar ? 220 : 80 }
        };
        switch (type)
        {
            case TouchElement.Button:
                element.Action = NewAction();
                break;
            case TouchElement.Bar:
                element.Buttons.Add(NewAction(true));
                break;
            case TouchElement.Radial:
                element.Center.Add(NewAction());
                element.Outer.Add(NewAction());
                break;
        }
        Layout.Elements.Add(element);
        SelectedElement = element;
        if (PreviewLevel == 0) PreviewLevel = 1;
        IsDirty = true;
    }

    internal TouchAction NewAction(bool bar = false) => new() { Id = bar ? NewId("button") : null, Label = "Key", Codes = [] };

    private string NewId(string prefix)
    {
        var ids = Layout.Elements.SelectMany(element => element.Buttons.Select(button => button.Id).Prepend(element.Id)).ToHashSet();
        return Enumerable.Range(1, ids.Count + 1).Select(number => prefix + number).First(id => !ids.Contains(id));
    }

    internal void RemoveElement(TouchElement element)
    {
        Layout.Elements.Remove(element);
        SelectedElement = null;
        IsDirty = true;
    }

    internal void MoveElement(TouchElement element, int direction)
    {
        var index = Layout.Elements.IndexOf(element);
        var next = index + direction;
        if (next < 0 || next >= Layout.Elements.Count) return;
        (Layout.Elements[index], Layout.Elements[next]) = (Layout.Elements[next], Layout.Elements[index]);
        IsDirty = true;
    }
}
