using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace Knossos.NET.Views.Templates.Mods;

public partial class ModCardView : UserControl
{
    public static readonly StyledProperty<bool> ListModeProperty =
        AvaloniaProperty.Register<ModCardView, bool>(nameof(ListMode));

    public bool ListMode
    {
        get => GetValue(ListModeProperty);
        set => SetValue(ListModeProperty, value);
    }

    public ModCardView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Classes.Set("narrow", Bounds.Width < 465);
        PointerEntered += (_, e) => Classes.Set("mouseHover", e.Pointer.Type == PointerType.Mouse);
        PointerExited += (_, _) => Classes.Remove("mouseHover");
    }
}
