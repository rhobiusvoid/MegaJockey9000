// Draws the first page of Setup for the guide. See tests\pictures.ps1.
using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MegaJockey
{
    static class SetupPicture
    {
        [STAThread]
        static void Main(string[] args)
        {
            new Application();
            Say.Use(args.Length > 1 ? args[1] : "en");
            var setup = new Setup(false);
            setup.Welcome(false);
            var page = (UIElement)setup.Window.Content;
            setup.Window.Content = null;
            var sheet = new Border { Child = page, Width = 560, Background = setup.Window.Background, Resources = setup.Window.Resources };
            TextBlock.SetForeground(sheet, setup.Window.Foreground);
            TextBlock.SetFontFamily(sheet, setup.Window.FontFamily);
            TextBlock.SetFontSize(sheet, 14);
            sheet.Measure(new Size(560, 2000));
            sheet.Arrange(new Rect(sheet.DesiredSize));
            sheet.UpdateLayout();
            var picture = new RenderTargetBitmap(560, (int)sheet.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            picture.Render(sheet);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(picture));
            using (var f = File.Create(args[0])) png.Save(f);
        }
    }
}
