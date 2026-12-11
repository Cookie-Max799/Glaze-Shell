using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace GlazeShell.App;

internal sealed partial class ShelfWebsitePreview
{
    private readonly HashSet<CoreWebView2Frame> _audioFrames = [];
    private double _audioVolume = 1;
    private bool _audioMuted = true;
    private bool _audioDocumentReady;
    private bool _audioGainPending;
    private bool _audioGainRunning;
    private int _audioDocumentVersion;

    internal void SetPreviewAudio(double volume, bool muted)
    {
        if (!double.IsFinite(volume)) return;
        var gain = Math.Clamp(volume, 0, 1);
        var changed = Math.Abs(_audioVolume - gain) >= 0.0001;
        _audioVolume = gain;
        _audioMuted = muted;
        RefreshWebsiteMute();
        if (changed && _ready) QueueWebsiteGain();
    }

    private async Task EnableWebsiteAudioAsync(WebView2 view, CoreWebView2 core)
    {
        core.IsMuted = true;
        try { await core.AddScriptToExecuteOnDocumentCreatedAsync(MediaVolumeBootstrap); }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
        if (!ReferenceEquals(_view, view)) return;
        core.FrameCreated += (_, args) => RegisterAudioFrame(view, args.Frame);
    }

    private void RegisterAudioFrame(WebView2 view, CoreWebView2Frame frame)
    {
        if (!ReferenceEquals(_view, view) || _audioFrames.Count >= 48 || !_audioFrames.Add(frame)) return;
        frame.Destroyed += (_, _) => _audioFrames.Remove(frame);
        frame.FrameCreated += (_, args) => RegisterAudioFrame(view, args.Frame);
        frame.DOMContentLoaded += (_, _) =>
        {
            if (ReferenceEquals(_view, view) && _visible) QueueWebsiteGain();
        };
    }

    private void PauseWebsiteAudioForNavigation()
    {
        _audioDocumentVersion++;
        _audioDocumentReady = false;
        RefreshWebsiteMute();
    }

    private void ResetWebsiteAudio()
    {
        _audioDocumentVersion++;
        _audioDocumentReady = false;
        _audioGainPending = false;
        _audioFrames.Clear();
        RefreshWebsiteMute();
    }

    private void RefreshWebsiteMute()
    {
        try
        {
            if (_view?.CoreWebView2 is { } browser)
                browser.IsMuted = !_visible || !_audioDocumentReady || _audioMuted || _audioVolume <= 0;
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
    }

    private void QueueWebsiteGain()
    {
        _audioGainPending = true;
        if (!_audioGainRunning) _ = ApplyPendingGainAsync();
    }

    private async Task ApplyPendingGainAsync()
    {
        _audioGainRunning = true;
        try
        {
            while (_audioGainPending)
            {
                _audioGainPending = false;
                if (_view is not { CoreWebView2: { } browser } view || !_visible) continue;

                var version = _audioDocumentVersion;
                var script = MediaVolumeBootstrap + FormattableString.Invariant(
                    $"globalThis[Symbol.for('GlazeShell.WebPreviewGain')]?.({_audioVolume:R});");
                await SafelyApplyGainAsync(async () => await browser.ExecuteScriptAsync(script));
                if (version != _audioDocumentVersion || !ReferenceEquals(_view, view)) continue;

                var frames = _audioFrames.ToArray();
                await Task.WhenAll(frames.Select(frame => SafelyApplyGainAsync(async () => await frame.ExecuteScriptAsync(script))));
                if (version != _audioDocumentVersion || !ReferenceEquals(_view, view) || _audioGainPending) continue;

                _audioDocumentReady = true;
                RefreshWebsiteMute();
            }
        }
        finally { _audioGainRunning = false; }
    }

    private static async Task SafelyApplyGainAsync(Func<Task<string>> run)
    {
        try { _ = await run(); }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException
            or InvalidOperationException or ArgumentException or NotSupportedException) { }
    }

    internal const string MediaVolumeBootstrap = """
        (() => {
            const key = Symbol.for('GlazeShell.WebPreviewGain');
            if (typeof globalThis[key] === 'function') return;
            let gain = 1;
            const tracked = new WeakMap();
            function apply(media) {
                if (!(media instanceof HTMLMediaElement)) return;
                const actual = media.volume;
                const last = tracked.get(media);
                const own = last && Math.abs(last.applied - actual) < 0.0001 ? last.own : actual;
                const applied = own * gain;
                tracked.set(media, {own, applied});
                if (Math.abs(applied - actual) >= 0.0001) media.volume = applied;
            }
            globalThis[key] = value => {
                if (!Number.isFinite(value)) return;
                gain = Math.max(0, Math.min(1, value));
                document.querySelectorAll('audio,video').forEach(apply);
            };
            for (const event of ['play', 'loadedmetadata', 'volumechange'])
                document.addEventListener(event, e => apply(e.target), true);
        })();
        """;
}
