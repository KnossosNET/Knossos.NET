using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Knossos.NET.ViewModels;
using System;
using System.ComponentModel;

namespace Knossos.NET.Views
{
    public partial class ModPropertiesPanel : UserControl
    {
        private ModPropertiesViewModel? model;
        private IInputElement? previousFocus;

        public ModPropertiesPanel()
        {
            InitializeComponent();
            DataContextChanged += (_, _) => BindModel(DataContext as ModPropertiesViewModel);
            SizeChanged += (_, _) => UpdateLayoutWidth();
            KeyDown += OnKeyDown;
        }

        internal bool ShowNavigation
        {
            set => PropertiesNavigation.IsVisible = value;
        }

        private void BindModel(ModPropertiesViewModel? value)
        {
            if (model != null) model.PropertyChanged -= OnModelChanged;
            model = value;
            previousFocus = null;
            if (model != null) model.PropertyChanged += OnModelChanged;
        }

        private void UpdateLayoutWidth()
        {
            // Avalonia uses logical pixels, including on high-density Android screens.
            var compact = Bounds.Width < 760;
            PropertiesNavigation.Width = compact ? 116 : 224;
            PropertiesLayout.Classes.Set("compact", compact);
        }

        private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(ModPropertiesViewModel.IsModalOpen)) return;
            if (model?.IsModalOpen == true)
            {
                previousFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
                Dispatcher.UIThread.Post(() => ModalClose.Focus());
            }
            else previousFocus?.Focus();
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (model?.IsModalOpen != true) return;
            if (e.Key == Key.Escape) { model.CloseModalCommand.Execute(null); e.Handled = true; }
            else if (model.IsMediaModal && !model.IsVideoModal && (e.Key == Key.Left || e.Key == Key.Right))
            {
                model.ChangeMediaCommand.Execute(e.Key == Key.Left ? "-1" : "1");
                e.Handled = true;
            }
        }

    }
}
