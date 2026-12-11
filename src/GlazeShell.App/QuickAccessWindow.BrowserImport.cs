using GlazeShell.Core.Models;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;

namespace GlazeShell.App;

public sealed partial class QuickAccessWindow
{
    private bool CanEditOpenSource(int number, int version) =>
        !_closed && !_readOnly && !RunningMode && IsOpenOrOpening && _editSlot == number &&
        _previewVersion == version && number is >= 1 and <= QuickAccessEntry.Limit;

    private async void OnPasteOpenWebsite(object sender, RoutedEventArgs e)
    {
        if (_editSlot is not { } number || !CanEditOpenSource(number, _previewVersion)) return;
        var version = _previewVersion;
        try { await ReadOpenWebsiteAsync(Clipboard.GetContent(), number, version); }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            if (CanEditOpenSource(number, version)) Feedback.Text = "Не удалось прочитать адрес. Вставь его в поле «Сайт».";
        }
    }

    private void OnShelfWebsiteDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.AcceptedOperation = _editSlot is { } number && CanEditOpenSource(number, _previewVersion) &&
            (e.DataView.Contains(StandardDataFormats.WebLink) || e.DataView.Contains(StandardDataFormats.Text))
            ? DataPackageOperation.Copy : DataPackageOperation.None;
        if (e.AcceptedOperation == DataPackageOperation.Copy) e.DragUIOverride.Caption = "Подставить адрес вкладки";
    }

    private async void OnShelfWebsiteDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.AcceptedOperation = DataPackageOperation.None;
        if (_editSlot is not { } number || !CanEditOpenSource(number, _previewVersion)) return;
        var version = _previewVersion;
        var deferral = e.GetDeferral();
        try
        {
            if (await ReadOpenWebsiteAsync(e.DataView, number, version))
                e.AcceptedOperation = DataPackageOperation.Copy;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            if (CanEditOpenSource(number, version)) Feedback.Text = "Не удалось прочитать адрес. Скопируй его из браузера.";
        }
        finally { deferral.Complete(); }
    }

    private async Task<bool> ReadOpenWebsiteAsync(DataPackageView data, int number, int version)
    {
        var site = data.Contains(StandardDataFormats.WebLink)
            ? QuickAccessEntry.ParseWebsite((await data.GetWebLinkAsync())?.AbsoluteUri) : null;
        if (site is null && data.Contains(StandardDataFormats.Text))
            site = QuickAccessEntry.ParseWebsite(await data.GetTextAsync());

        if (!CanEditOpenSource(number, version)) return false;
        if (site is null)
        {
            Feedback.Text = "Скопируй адрес HTTP(S) из адресной строки браузера или перетащи значок рядом с адресом.";
            _adaptiveHeight.RequestMeasure();
            return false;
        }

        Address.Text = site.AbsoluteUri;
        Feedback.Text = "Проверь адрес и нажми «Сохранить сайт». Вход из внешнего браузера не переносится.";
        _adaptiveHeight.RequestMeasure();
        return true;
    }
}
