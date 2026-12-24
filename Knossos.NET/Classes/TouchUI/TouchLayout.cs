using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Knossos.NET.Classes.TouchUI;

internal sealed class TouchLayout
{
    private const string DefaultResource = "Knossos.NET.TouchUI.Default.json";
    private static readonly Lazy<string> DefaultJson = new(() =>
    {
        using var reader = new StreamReader(typeof(TouchLayout).Assembly.GetManifestResourceStream(DefaultResource)!);
        return reader.ReadToEnd();
    });

    private static readonly TouchLayoutJson Writer = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    });

    public int SchemaVersion { get; set; } = 1;
    public int InitialHudMode { get; set; } = 1;
    public string? ProfileName { get; set; }
    public List<TouchElement> Elements { get; set; } = [];
    public Dictionary<string, int[]>? CodeMap { get; set; }
    public Dictionary<string, TouchAction>? Actions { get; set; }
    public Dictionary<string, TouchAction>? Buttons { get; set; }

    public static TouchLayout CreateDefault() => Parse(DefaultJson.Value);

    public static TouchLayout Parse(string json)
    {
        var source = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("A TouchUI layout must be a JSON object.");
        if (!source.ContainsKey("elements"))
        {
            var inherited = JsonNode.Parse(DefaultJson.Value)!.AsObject();
            foreach (var field in new[] { "schemaVersion", "initialHudMode", "codeMap", "actions", "buttons", "profileName" })
                if (source.TryGetPropertyValue(field, out var value)) inherited[field] = value?.DeepClone();
            source = inherited;
        }

        var layout = source.Deserialize(TouchLayoutJson.Default.TouchLayout)!;
        layout.Validate();
        layout.ApplyLegacyBindings();
        return layout;
    }

    public string ToJson(bool indented = true)
    {
        Validate();
        return JsonSerializer.Serialize(this, (indented ? Writer : TouchLayoutJson.Default).TouchLayout);
    }

    private void ApplyLegacyBindings()
    {
        if (CodeMap == null && Actions == null && Buttons == null) return;
        foreach (var element in Elements)
        {
            switch (element.Type)
            {
                case TouchElement.Bar:
                    foreach (var button in element.Buttons) Resolve(button, Buttons, false);
                    break;
                case TouchElement.Button:
                    Resolve(element.Action!, Buttons, false);
                    break;
                case TouchElement.Radial:
                    foreach (var action in element.Center.Concat(element.Outer)) Resolve(action, Actions, true);
                    break;
                case TouchElement.Joystick when element.RingAction != null:
                    Resolve(element.RingAction, Actions, true);
                    break;
            }
        }
        CodeMap = null;
        Actions = null;
        Buttons = null;
    }

    private void Resolve(TouchAction action, Dictionary<string, TouchAction>? overrides, bool allowLabel)
    {
        TouchAction? binding = null;
        if (action.Id != null) overrides?.TryGetValue(action.Id, out binding);
        if (binding == null && allowLabel && action.Label != null) overrides?.TryGetValue(action.Label, out binding);
        action.Label = binding?.Label ?? action.Label;
        action.Description = binding?.Description ?? action.Description;
        action.Codes = binding?.Codes ?? action.Codes?.SelectMany(code =>
            CodeMap != null && CodeMap.TryGetValue(code.ToString(System.Globalization.CultureInfo.InvariantCulture), out var mapped)
                ? mapped : [code]).ToArray();
    }

    private void Validate()
    {
        Require(SchemaVersion == 1, "Unsupported TouchUI schema version.");
        Require(InitialHudMode is >= 0 and <= 3, "Initial level must be between 0 and 3.");
        Require(Elements != null, "A TouchUI layout needs an elements array.");
        var ids = new HashSet<string>(StringComparer.Ordinal) { "btnToggle" };
        var joysticks = 0;
        foreach (var element in Elements!)
        {
            Require(element is { Position: not null, Size: not null }, "An element is missing its geometry.");
            AddId(element!.Id, ids);
            ValidateModes(element.Modes);
            var position = element.Position;
            Range(position.X, 0, 1, "Horizontal position");
            Range(position.Y, 0, 1, "Vertical position");
            foreach (var margin in new[] { position.LeftDp, position.TopDp, position.RightDp, position.BottomDp })
                Range(margin, 0, 4096, "Margin");
            var size = element.Size;
            foreach (var dimension in new[] { size.WidthDp, size.HeightDp, size.MaxWidthDp, size.MaxHeightDp })
                Range(dimension, 0, 4096, "Size");
            Range(size.WidthPercent, 0, 1, "Width fraction");
            Range(size.HeightPercent, 0, 1, "Height fraction");
            Range(size.WidthOffsetDp, -4096, 4096, "Width offset");
            Range(size.HeightOffsetDp, -4096, 4096, "Height offset");
            Require(size.HeightDp > 0 || size.HeightPercent > 0, $"{element.Id} needs a height.");
            if (!element.IsSquare)
                Require(size.WidthDp > 0 || size.WidthPercent > 0, $"{element.Id} needs a width.");
            Require(element.Buttons != null && element.Center != null && element.Outer != null, "Action lists must be arrays.");
            switch (element.Type)
            {
                case TouchElement.Bar:
                    Require(element.Align is "start" or "end", "Invalid button bar alignment.");
                    foreach (var button in element.Buttons!)
                    {
                        ValidateAction(button, true);
                        AddId(button.Id, ids);
                    }
                    break;
                case TouchElement.Button:
                    ValidateAction(element.Action, true);
                    break;
                case TouchElement.Radial:
                    Require(element.Center!.Count is >= 1 and <= 3, "A wheel needs 1 to 3 center actions.");
                    Require(element.Outer!.Count > 0, "A wheel needs at least one outer action.");
                    foreach (var action in element.Center.Concat(element.Outer)) ValidateAction(action, false);
                    Range(element.InnerRadiusRatio, .38, .72, "Inner radius ratio");
                    Range(element.FirstOuterActionAngle, -360, 360, "First outer action angle");
                    Range(element.LabelScale, .7, 1.4, "Label scale");
                    break;
                case TouchElement.Joystick:
                    Require(++joysticks == 1, "A layout supports one joystick.");
                    Range(element.Deadzone, 0, .5, "Deadzone");
                    if (element.RingAction != null) ValidateAction(element.RingAction, false);
                    break;
                default:
                    throw new JsonException($"Unknown TouchUI element type {element.Type}.");
            }
        }
        if (CodeMap != null)
            foreach (var codes in CodeMap.Values) ValidateCodes(codes);
        if (Actions != null) ValidateOverrides(Actions);
        if (Buttons != null)
        {
            Require(!Buttons.ContainsKey("btnToggle"), "The level switch is always available.");
            ValidateOverrides(Buttons);
        }
    }

    private static void AddId(string? id, HashSet<string> ids) =>
        Require(!string.IsNullOrWhiteSpace(id) && ids.Add(id), $"The ID '{id}' is blank, duplicated or reserved.");

    private static void ValidateOverrides(Dictionary<string, TouchAction> overrides)
    {
        foreach (var action in overrides.Values)
        {
            Require(action != null, "A binding override must be an object.");
            if (action!.Codes != null) ValidateCodes(action.Codes);
        }
    }

    private static void ValidateAction(TouchAction? action, bool allowKeyboard)
    {
        Require(action?.Label != null, "Every action needs a label.");
        Require(action!.Command == null || (allowKeyboard && action.Command == "keyboard"), "Invalid action command.");
        if (action.Command == null) ValidateCodes(action.Codes);
        Range(action.Weight, .001, 1000, "Action weight");
        Range(action.HeightDp, 1, 4096, "Button height");
        Range(action.MinWidthDp, 0, 4096, "Button minimum width");
        Range(action.TextSp, 1, 96, "Button text size");
        if (action.Modes != null) ValidateModes(action.Modes);
    }

    internal static bool IsKeyCode(int code) => code is >= 1 and <= 12 or >= 20 and <= 23 or >= 30 and <= 36
        or >= 40 and <= 59 or >= 1001 and < 1512 or >= 2001 and <= 2003;

    private static void ValidateCodes(int[]? codes)
    {
        Require(codes != null, "An action needs a codes array (it can be empty).");
        foreach (var code in codes!) Require(IsKeyCode(code), $"Unknown TouchUI key code {code}.");
    }

    private static void ValidateModes(int[]? modes) =>
        Require(modes != null && modes.All(mode => mode is >= 0 and <= 3), "Visibility levels must be between 0 and 3.");

    private static void Range(double value, double min, double max, string field) =>
        Require(double.IsFinite(value) && value >= min && value <= max, $"{field} must be between {min} and {max}.");

    private static void Require([DoesNotReturnIf(false)] bool condition, string error)
    {
        if (!condition) throw new JsonException(error);
    }
}

internal sealed class TouchElement : ObservableObject
{
    public const string Bar = "buttonBar", Button = "button", Radial = "radial", Joystick = "joystick";
    private string id = "";
    public string Id { get => id; set => SetProperty(ref id, value); }
    public string Type { get; set; } = Button;
    public string? Description { get; set; }
    public int[] Modes { get; set; } = [1, 2, 3];
    public TouchPosition Position { get; set; } = new();
    public TouchSize Size { get; set; } = new();
    public string Align { get; set; } = "start";
    public List<TouchAction> Buttons { get; set; } = [];
    public List<TouchAction> Center { get; set; } = [];
    public List<TouchAction> Outer { get; set; } = [];
    public TouchAction? Action { get; set; }
    public TouchAction? RingAction { get; set; }
    public double InnerRadiusRatio { get; set; } = .56;
    public double FirstOuterActionAngle { get; set; } = -90;
    public double LabelScale { get; set; } = 1;
    public double Deadzone { get; set; } = .12;

    [JsonIgnore] public bool IsSquare => Type is Radial or Joystick;

    public TouchBounds GetBounds(double width, double height)
    {
        var availableWidth = Math.Max(0, width - Position.LeftDp - Position.RightDp);
        var availableHeight = Math.Max(0, height - Position.TopDp - Position.BottomDp);
        var targetHeight = Fit(Size.HeightDp, Size.HeightPercent * height, Size.HeightOffsetDp, Size.MaxHeightDp, availableHeight);
        var targetWidth = IsSquare ? Math.Min(targetHeight, availableWidth) :
            Fit(Size.WidthDp, Size.WidthPercent * width, Size.WidthOffsetDp, Size.MaxWidthDp, availableWidth);
        if (IsSquare)
        {
            if (Size.MaxWidthDp > 0) targetWidth = Math.Min(targetWidth, Size.MaxWidthDp);
            targetHeight = targetWidth;
        }
        return new(Position.LeftDp + (availableWidth - targetWidth) * Position.X,
            Position.TopDp + (availableHeight - targetHeight) * Position.Y, targetWidth, targetHeight);
    }

    private static double Fit(double fixedDp, double relative, double offset, double max, double available) =>
        Math.Clamp((fixedDp > 0 ? fixedDp : relative) + offset, 0, max > 0 ? Math.Min(max, available) : available);
}

internal sealed class TouchAction : ObservableObject
{
    public string? Id { get; set; }
    private string? label;
    public string? Label { get => label; set => SetProperty(ref label, value); }
    public string? Description { get; set; }
    public string? Command { get; set; }
    public int[]? Codes { get; set; }
    public int[]? Modes { get; set; }
    public double Weight { get; set; } = 1;
    public double MinWidthDp { get; set; }
    public double HeightDp { get; set; } = 28;
    public double TextSp { get; set; } = 10;
}

internal sealed class TouchPosition
{
    public double X { get; set; }
    public double Y { get; set; }
    public double LeftDp { get; set; }
    public double TopDp { get; set; }
    public double RightDp { get; set; }
    public double BottomDp { get; set; }
}

internal sealed class TouchSize
{
    public double WidthDp { get; set; }
    public double HeightDp { get; set; }
    public double WidthPercent { get; set; }
    public double HeightPercent { get; set; }
    public double WidthOffsetDp { get; set; }
    public double HeightOffsetDp { get; set; }
    public double MaxWidthDp { get; set; }
    public double MaxHeightDp { get; set; }
}

internal readonly record struct TouchBounds(double X, double Y, double Width, double Height);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TouchLayout))]
internal partial class TouchLayoutJson : JsonSerializerContext;
