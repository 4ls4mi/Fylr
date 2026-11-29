using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Fylr;

sealed partial class FylrWindow
{
    Window BuildDeleteConfirmation(string phrase)
    {
        const string title = "Delete permanently", glyph = "\uEA39";
        var body = ConfirmationText($"Delete {phrase} permanently?", "Permanent deletion bypasses the Recycle Bin.", glyph, destructive: true);
#if FYLR_REVIEW_BASELINE
        // The unmodified parent release uses Cancel as its default in ConfirmAction.
        return ActionDialog(title, body, "Delete permanently", glyph, destructive: true);
#else
        return ActionDialog(title, body, "Delete", glyph, destructive: true, primaryIsDefault: true);
#endif
    }

    bool CaptureDeleteConfirmation(string output, string sampleName = "session.rig")
    {
        if (!visualTest) throw new InvalidOperationException("Dialog capture requires screenshot mode.");
        var dialog = BuildDeleteConfirmation($"“{sampleName}”");
        bool saved = false;
        Exception? captureFailure = null;
        // The capture takes no filesystem action on the named item. Closing simply returns from ShowDialog.
        dialog.ContentRendered += (_, _) => dialog.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var surface = (FrameworkElement)dialog.Content;
                surface.UpdateLayout();
                var image = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth),
                    (int)Math.Ceiling(surface.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                image.Render(surface);
                var file = Path.GetFullPath(output);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using var stream = File.Create(file);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                encoder.Save(stream);
                saved = true;
            }
            catch (Exception error) { captureFailure = error; }
            finally { dialog.DialogResult = false; }
        }, DispatcherPriority.ApplicationIdle);
        dialog.ShowDialog();
        if (captureFailure != null) throw new IOException("Could not capture the Fylr confirmation.", captureFailure);
        return saved;
    }
}
