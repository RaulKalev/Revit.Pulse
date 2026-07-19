using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pulse.Core.Settings;
using Pulse.UI.Services;
using Xunit;

namespace Pulse.Core.Tests
{
    public class DiagramExportServiceTests
    {
        [Fact]
        public void SavePng_UsesConfiguredPaperDimensionsAtRequestedDpi()
        {
            string path = Path.Combine(Path.GetTempPath(), $"Pulse-Diagram-{Guid.NewGuid():N}.png");
            Exception failure = null;

            var thread = new Thread(() =>
            {
                try
                {
                    var canvas = new Canvas
                    {
                        Width = 200,
                        Height = 100,
                        Background = Brushes.White
                    };
                    canvas.Children.Add(new Border
                    {
                        Width = 200,
                        Height = 100,
                        Background = Brushes.DarkRed
                    });
                    canvas.Measure(new Size(200, 100));
                    canvas.Arrange(new Rect(0, 0, 200, 100));
                    canvas.UpdateLayout();

                    var paper = new PaperSizeConfig
                    {
                        Name = "Test",
                        WidthMm = 25.4,
                        HeightMm = 12.7
                    };

                    DiagramExportService.SavePng(
                        canvas,
                        new Rect(0, 0, 200, 100),
                        paper,
                        96,
                        Brushes.White,
                        path);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            try
            {
                if (failure != null) throw failure;
                using (var stream = File.OpenRead(path))
                {
                    var decoder = new PngBitmapDecoder(
                        stream,
                        BitmapCreateOptions.PreservePixelFormat,
                        BitmapCacheOption.OnLoad);
                    Assert.Equal(96, decoder.Frames[0].PixelWidth);
                    Assert.Equal(48, decoder.Frames[0].PixelHeight);
                }
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }
    }
}
