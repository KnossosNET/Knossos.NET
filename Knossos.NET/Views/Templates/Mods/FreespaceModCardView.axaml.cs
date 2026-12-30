using Avalonia.Controls;
using System;

namespace Knossos.NET.Views.Templates.Mods;

public partial class FreespaceModCardView : UserControl
{
    public FreespaceModCardView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Banner.Height = Math.Clamp(Bounds.Width / 4, 64, 192);
    }
}