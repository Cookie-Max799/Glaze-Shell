using GlazeShell.Core.Models;
using Windows.Media.Audio;
using Windows.Media.Render;
using Windows.Storage;

namespace GlazeShell.Windows.Audio;

public sealed class EqualizerPreview : IDisposable
{
    private readonly AudioGraph _graph;
    private readonly AudioFileInputNode _source;
    private readonly AudioDeviceOutputNode _output;
    private readonly EqualizerEffectDefinition _effect;
    private bool _disposed;

    private EqualizerPreview(AudioGraph graph, AudioFileInputNode source, AudioDeviceOutputNode output)
    {
        _graph = graph;
        _source = source;
        _output = output;
        _effect = new EqualizerEffectDefinition(graph);
        if (_effect.Bands.Count != EqualizerPreset.Frequencies.Length)
            throw new NotSupportedException("Unexpected system equalizer band count.");
        for (var i = 0; i < _effect.Bands.Count; i++)
        {
            _effect.Bands[i].FrequencyCenter = EqualizerPreset.Frequencies[i];
            _effect.Bands[i].Bandwidth = EqualizerPreset.BandwidthOctaves;
        }
        source.AddOutgoingConnection(output);
        source.EffectDefinitions.Add(_effect);
        source.FileCompleted += OnOutputEnded;
        graph.UnrecoverableErrorOccurred += OnOutputError;
    }

    public event Action<bool>? Ended;

    public static async Task<EqualizerPreview> CreateAsync(StorageFile file)
    {
        var result = await AudioGraph.CreateAsync(new AudioGraphSettings(AudioRenderCategory.Media));
        if (result.Status != AudioGraphCreationStatus.Success)
            throw new InvalidOperationException("Audio graph is unavailable.");
        var graph = result.Graph;
        AudioFileInputNode? source = null;
        AudioDeviceOutputNode? output = null;
        try
        {
            var stream = await graph.CreateFileInputNodeAsync(file);
            if (stream.Status != AudioFileNodeCreationStatus.Success)
                throw new InvalidOperationException("The selected file cannot be decoded.");
            source = stream.FileInputNode;
            var target = await graph.CreateDeviceOutputNodeAsync();
            if (target.Status != AudioDeviceNodeCreationStatus.Success)
                throw new InvalidOperationException("No playback device is available.");
            output = target.DeviceOutputNode;
            return new EqualizerPreview(graph, source, output);
        }
        catch
        {
            source?.Dispose();
            output?.Dispose();
            graph.Dispose();
            throw;
        }
    }

    public void Start() => _graph.Start();

    public void Update(EqualizerPreset preset, bool bypass)
    {
        if (_disposed) return;
        var gains = preset.GetGains();
        _source.OutgoingGain = 0.35 * EqualizerPreset.LinearGain(preset.GetHeadroomDb());
        for (var i = 0; i < gains.Length; i++)
            _effect.Bands[i].Gain = EqualizerPreset.LinearGain(bypass ? 0 : gains[i]);
    }

    private void OnOutputEnded(AudioFileInputNode source, object args) => Ended?.Invoke(false);

    private void OnOutputError(AudioGraph source, AudioGraphUnrecoverableErrorOccurredEventArgs args) => Ended?.Invoke(true);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _source.FileCompleted -= OnOutputEnded;
        _graph.UnrecoverableErrorOccurred -= OnOutputError;
        try { _graph.Stop(); }
        finally
        {
            _source.Dispose();
            _output.Dispose();
            _graph.Dispose();
        }
    }
}
