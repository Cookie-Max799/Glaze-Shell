using GlazeShell.App.Theming;
using GlazeShell.Windows.Audio;
using GlazeShell.Windows.Switching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace GlazeShell.App;

public sealed partial class QuickAccessWindow
{
    private readonly Dictionary<int, (int Volume, bool Muted)> _shelfWebAudio = [];
    private bool _settingShelfAudio;
    private WindowAudioState? _shelfWindowAudio;
    private int _nativeAudioVolumeVersion;
    private int _nativeAudioReadVersion;
    private bool _nativeMuteBusy;

    private (int Volume, bool Muted) WebsiteAudio(int slot) =>
        _shelfWebAudio.TryGetValue(slot, out var setting) ? setting : (100, true);

    private bool TryGetAudioIdentity(out PreviewWindowIdentity identity)
    {
        identity = default;
        if (CurrentSlot is not { Entry.IsWebsite: false } slot ||
            !_slotWindows.TryGetValue(slot.Number, out var selected) || !selected.Identity.Exists) return false;
        identity = selected.Identity;
        return true;
    }

    private void InvalidateShelfAudio()
    {
        _nativeAudioVolumeVersion++;
        _nativeAudioReadVersion++;
        _shelfWindowAudio = null;
        ShelfAudioFlyout.Hide();
        ShowShelfAudio();
    }

    private void ShowShelfAudio()
    {
        var slot = CurrentSlot;
        var website = slot?.Entry.IsWebsite == true;
        var web = website ? WebsiteAudio(slot!.Number) : default;
        var state = _shelfWindowAudio;
        var muted = website ? web.Muted || web.Volume == 0 : state is null || state.Value.Muted || state.Value.Volume <= 0;
        var volume = website ? web.Volume : state is { } audio ? (int)Math.Round(audio.Volume * 100) : 0;
        ShelfAudioGlyph.Glyph = muted ? "\uE74F" : "\uE767";
        var label = muted ? "Включить звук" : "Выключить звук";
        AutomationProperties.SetName(ShelfAudioButton, label);
        ShelfAudioSlider.IsEnabled = website || state.HasValue;
        _settingShelfAudio = true;
        try { ShelfAudioSlider.Value = volume; }
        finally { _settingShelfAudio = false; }

        ShelfAudioStatus.Text = website
            ? $"{volume}% · звук этой страницы"
            : state.HasValue ? $"{volume}% · аудиосессия приложения"
            : "Нет отдельной аудиосессии. Запусти звук в приложении и снова открой меню.";
    }

    private void OnShelfAudioOpened(object sender, object args)
    {
        ThemeApplicator.ApplyTransientTheme(ShelfAudioButton);
        ShowShelfAudio();
        if (CurrentSlot is { Entry.IsWebsite: false }) _ = RefreshWindowAudioAsync();
    }

    private async Task RefreshWindowAudioAsync()
    {
        var version = ++_nativeAudioReadVersion;
        if (_closed || !IsOpenOrOpening || !TryGetAudioIdentity(out var identity)) return;
        var state = await Task.Run(() => WindowAudioMixer.Read(identity));
        if (version != _nativeAudioReadVersion || !AudioIdentityIsCurrent(identity)) return;
        _shelfWindowAudio = state;
        ShowShelfAudio();
    }

    private bool AudioIdentityIsCurrent(PreviewWindowIdentity identity) =>
        !_closed && IsOpenOrOpening && TryGetAudioIdentity(out var active) && active == identity;

    private async void OnShelfAudioMute(object sender, RoutedEventArgs args)
    {
        if (_closed || !IsOpenOrOpening || CurrentSlot is not { } slot) return;
        if (slot.Entry.IsWebsite)
        {
            var setting = WebsiteAudio(slot.Number);
            var unmute = setting.Muted || setting.Volume == 0;
            var volume = unmute && setting.Volume == 0 ? 50 : setting.Volume;
            UpdateWebsiteAudio(slot.Number, volume, !unmute);
            return;
        }

        if (_nativeMuteBusy || !TryGetAudioIdentity(out var identity))
        {
            if (!_nativeMuteBusy) Feedback.Text = "Окно приложения ещё не найдено.";
            return;
        }
        _nativeMuteBusy = true;
        var version = ++_nativeAudioReadVersion;
        try
        {
            var state = await Task.Run(() =>
            {
                if (WindowAudioMixer.Read(identity) is not { } current) return null;
                if (current.Volume <= 0f && WindowAudioMixer.SetVolume(identity, .5f) is null) return null;
                return WindowAudioMixer.SetMute(identity, !current.Muted && current.Volume > 0f);
            });
            if (version != _nativeAudioReadVersion || !AudioIdentityIsCurrent(identity)) return;
            _shelfWindowAudio = state;
            ShowShelfAudio();
            Feedback.Text = state.HasValue ? "" : "Windows не нашла отдельную аудиосессию этого окна.";
        }
        finally { _nativeMuteBusy = false; }
    }

    private async void OnShelfAudioVolumeChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (_settingShelfAudio || _closed || !IsOpenOrOpening || CurrentSlot is not { } slot) return;
        var volume = (int)Math.Round(args.NewValue);
        if (slot.Entry.IsWebsite)
        {
            UpdateWebsiteAudio(slot.Number, volume, WebsiteAudio(slot.Number).Muted);
            return;
        }
        if (!TryGetAudioIdentity(out var identity)) return;
        var request = ++_nativeAudioVolumeVersion;
        await Task.Delay(85);
        if (request != _nativeAudioVolumeVersion || !AudioIdentityIsCurrent(identity)) return;
        var version = ++_nativeAudioReadVersion;
        var state = await Task.Run(() => WindowAudioMixer.SetVolume(identity, volume / 100f));
        if (request != _nativeAudioVolumeVersion || version != _nativeAudioReadVersion || !AudioIdentityIsCurrent(identity)) return;
        _shelfWindowAudio = state;
        ShowShelfAudio();
    }

    private void UpdateWebsiteAudio(int slot, int volume, bool muted)
    {
        volume = Math.Clamp(volume, 0, 100);
        _shelfWebAudio[slot] = (volume, muted);
        _webPreview?.SetPreviewAudio(volume / 100d, muted);
        ShowShelfAudio();
    }
}
