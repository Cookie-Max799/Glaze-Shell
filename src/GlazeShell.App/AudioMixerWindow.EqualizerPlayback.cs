using System.Diagnostics.CodeAnalysis;
using GlazeShell.Windows.Audio;
using Microsoft.UI.Xaml;
using Windows.Storage.Pickers;

namespace GlazeShell.App;

[SuppressMessage("Design", "CA1001", Justification = "The Window Closed event disposes the owned preview.")]
public sealed partial class AudioMixerWindow
{
    private static readonly string[] PreviewExtensions = [".mp3", ".wav", ".flac", ".m4a", ".aac", ".wma"];
    private EqualizerPreview? _eqPreview;
    private bool _eqPicking;
    private int _eqPreviewVersion;

    private async void OnPreviewEq(object sender, RoutedEventArgs args)
    {
        if (_eqPicking) return;
        if (_eqPreview is not null)
        {
            StopEqPreview();
            EqualizerStatus.Text = "Прослушивание остановлено.";
            return;
        }

        _eqPicking = true;
        PreviewEqButton.IsEnabled = false;
        var version = ++_eqPreviewVersion;
        EqualizerPreview? pending = null;
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _handle);
            foreach (var extension in PreviewExtensions) picker.FileTypeFilter.Add(extension);
            var file = await picker.PickSingleFileAsync();
            if (file is null || _closed || !_eqExpanded || version != _eqPreviewVersion) return;
            pending = await EqualizerPreview.CreateAsync(file);
            if (_closed || !_eqExpanded || version != _eqPreviewVersion) return;
            var preview = pending;
            preview.Ended += error => _ = DispatcherQueue.TryEnqueue(() =>
            {
                if (_closed || !ReferenceEquals(_eqPreview, preview)) return;
                StopEqPreview();
                EqualizerStatus.Text = error ? "Устройство воспроизведения стало недоступно." : "Прослушивание завершено.";
            });
            _eqPreview = preview;
            pending = null;
            BypassEqButton.IsChecked = false;
            BypassEqButton.IsEnabled = true;
            preview.Update(ReadEqualizer("Glaze Shell"), bypass: false);
            preview.Start();
            PreviewEqButton.Content = "Остановить";
            EqualizerStatus.Text = $"Звучит в Glaze: {file.Name}";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            if (!_closed && version == _eqPreviewVersion)
            {
                StopEqPreview();
                EqualizerStatus.Text = "Не удалось воспроизвести файл. Проверь формат и устройство вывода.";
            }
        }
        finally
        {
            try { pending?.Dispose(); }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { }
            _eqPicking = false;
            if (!_closed)
            {
                PreviewEqButton.IsEnabled = true;
                if (IsPresented) _shownAt = Environment.TickCount64;
            }
        }
    }

    private void OnBypassEq(object sender, RoutedEventArgs args) => ApplyEqPreview();

    private void ApplyEqPreview()
    {
        if (_eqPreview is null) return;
        try { _eqPreview.Update(ReadEqualizer("Glaze Shell"), BypassEqButton.IsChecked == true); }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            StopEqPreview();
            EqualizerStatus.Text = "Прослушивание остановлено: звук не удалось обновить.";
        }
    }

    private void StopEqPreview()
    {
        _eqPreviewVersion++;
        var preview = _eqPreview;
        _eqPreview = null;
        try { preview?.Dispose(); }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { }
        if (_closed) return;
        BypassEqButton.IsEnabled = false;
        PreviewEqButton.Content = "Открыть аудио";
    }
}
