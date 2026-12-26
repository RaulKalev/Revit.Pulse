using System;
using System.Windows;
using System.Windows.Controls;
using Pulse.Core.Graph.Canvas;
using Pulse.Core.Settings;

namespace Pulse.UI.Controls
{
    /// <summary>A small picture of a symbol, with the colours and lines it has in the diagram.</summary>
    public sealed class SymbolPicture : Decorator
    {
        public static readonly DependencyProperty SymbolProperty = DependencyProperty.Register(
            nameof(Symbol), typeof(CustomSymbolDefinition), typeof(SymbolPicture),
            new PropertyMetadata(null, (sender, _) => ((SymbolPicture)sender).Draw()));

        public CustomSymbolDefinition Symbol
        {
            get => (CustomSymbolDefinition)GetValue(SymbolProperty);
            set => SetValue(SymbolProperty, value);
        }

        private readonly DiagramVisualHost _host = new DiagramVisualHost { IsHitTestVisible = false };

        public SymbolPicture()
        {
            _host.SetResourceReference(DiagramVisualHost.PaperProperty, "Surface.Content");
            Child = _host;
            SizeChanged += (_, __) => Draw();
        }

        private void Draw()
        {
            if (ActualWidth < 1 || ActualHeight < 1) return;
            _host.SetSnapshot(new DiagramLayoutEngine().Picture(Symbol, ActualWidth, ActualHeight), DiagramDirtyLayers.All);
        }
    }
}
