using System.Globalization;
using GlazeShell.Core.Configuration;
using GlazeShell.Core.Models;
using GlazeShell.Data.Persistence;
using GlazeShell.Infrastructure.System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.ApplicationModel.DataTransfer;

namespace GlazeShell.App;

public sealed partial class AudioMixerWindow
{
    private static readonly EqualizerPreset[] BuiltInEqualizerPresets =
    [
        new("Ровный", 0, 0, 0, 0),
        new("Больше баса", 5, 1, 0, 0),
        new("Речь и подкасты", -4, -2, 4, 1),
        new("Мягкие верха", 0, 1, -2, -4),
    ];

    private EqualizerPresetStore? _eqStore;
    private IReadOnlyList<EqualizerPreset> _customEq = [];
    private bool _eqExpanded;
    private bool _eqInitializing;

    private void OnToggleEqualizer(object sender, RoutedEventArgs args)
    {
        _eqExpanded = !_eqExpanded;
        EqualizerChevron.Glyph = _eqExpanded ? "\uE70E" : "\uE70D";
        AutomationProperties.SetName(EqualizerToggle, _eqExpanded ? "Свернуть эквалайзер" : "Развернуть эквалайзер");
        if (_eqExpanded)
        {
            if (_eqStore is null) LoadEqualizerPresets();
            EqualizerPane.Visibility = Visibility.Visible;
            EqualizerPane.IsHitTestVisible = true;
            _adaptiveHeight.RequestMeasure();
            TopBarPopupMotion.Show(EqualizerPane, _themes.ReduceMotion, slide: false);
        }
        else
        {
            StopEqPreview();
            EqualizerPresets.IsDropDownOpen = false;
            EqualizerPane.IsHitTestVisible = false;
            TopBarPopupMotion.Hide(EqualizerPane, _themes.ReduceMotion, () =>
            {
                if (_closed || _eqExpanded) return;
                EqualizerPane.Visibility = Visibility.Collapsed;
                _adaptiveHeight.RequestMeasure();
            }, slide: false);
        }
    }

    private void LoadEqualizerPresets()
    {
        _eqStore = new EqualizerPresetStore(UserDataPaths.GetRootDirectory(GlazeShellConfiguration.CreateDefault()));
        var (presets, canWrite) = _eqStore.Load();
        _customEq = presets;
        SaveEqButton.IsEnabled = canWrite;
        if (!canWrite) EqualizerStatus.Text = "Не удалось прочитать пресеты. Исходный файл сохранён.";
        PopulateEqualizerPresets(BuiltInEqualizerPresets[0]);
    }

    private void PopulateEqualizerPresets(EqualizerPreset preset)
    {
        EqualizerPresets.ItemsSource = BuiltInEqualizerPresets.Concat(_customEq).ToArray();
        EqualizerPresets.SelectedItem = preset;
    }

    private EqualizerPreset ReadEqualizer(string name) =>
        new(name, EqBass.Value, EqLowMid.Value, EqPresence.Value, EqAir.Value);

    private void OnEqPresetChanged(object sender, SelectionChangedEventArgs args)
    {
        if (EqualizerPresets.SelectedItem is not EqualizerPreset preset) return;
        _eqInitializing = true;
        EqBass.Value = preset.Bass;
        EqLowMid.Value = preset.LowMid;
        EqPresence.Value = preset.Presence;
        EqAir.Value = preset.Air;
        EqualizerName.Text = _customEq.Contains(preset) ? preset.Name : "";
        _eqInitializing = false;
        PaintEqualizerGains();
    }

    private void OnEqGainChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (!_eqInitializing && EqAirValue is not null && EqAir is not null)
            PaintEqualizerGains();
    }

    private void PaintEqualizerGains()
    {
        static string Decibels(double db) => db.ToString("+0;-0;0", CultureInfo.CurrentCulture) + " дБ";
        EqBassValue.Text = Decibels(EqBass.Value);
        EqLowMidValue.Text = Decibels(EqLowMid.Value);
        EqPresenceValue.Text = Decibels(EqPresence.Value);
        EqAirValue.Text = Decibels(EqAir.Value);
        ApplyEqPreview();
    }

    private void OnSaveEq(object sender, RoutedEventArgs args)
    {
        if (_eqStore is null || !SaveEqButton.IsEnabled) return;
        var preset = ReadEqualizer(EqualizerName.Text.Trim());
        if (!preset.IsValid())
        { EqualizerStatus.Text = "Введи название своего пресета."; return; }
        if (BuiltInEqualizerPresets.Any(item => string.Equals(item.Name, preset.Name, StringComparison.OrdinalIgnoreCase)))
        { EqualizerStatus.Text = "Это имя занято готовым пресетом. Выбери другое."; return; }

        var others = _customEq.Where(item => !string.Equals(item.Name, preset.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (others.Length >= EqualizerPreset.Limit)
        { EqualizerStatus.Text = "Достигнут лимит в 32 пресета. Введи имя существующего, чтобы обновить его."; return; }

        try
        {
            var next = others.Append(preset).ToArray();
            _eqStore.Save(next);
            _customEq = next;
            PopulateEqualizerPresets(preset);
            EqualizerStatus.Text = $"Сохранено: {preset.Name}";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        { EqualizerStatus.Text = "Не удалось сохранить пресет."; }
    }

    private void OnCopyEq(object sender, RoutedEventArgs args)
    {
        try
        {
            var data = new DataPackage();
            data.SetText(ReadEqualizer("Glaze Shell").ToEqualizerApoText());
            Clipboard.SetContent(data);
            EqualizerStatus.Text = "Скопировано. Применяется отдельно в Equalizer APO, если он установлен.";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        { EqualizerStatus.Text = "Не удалось скопировать настройки."; }
    }
}
