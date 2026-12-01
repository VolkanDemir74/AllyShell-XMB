using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AllyShell.Core.Audio;

public sealed class MenuSoundService : IDisposable
{
    private readonly Dictionary<AudioEvent,AudioVoice> _voices=[];
    private readonly object _gate=new();
    private AudioVoice? _music;
    private string? _packagePath;
    public SoundSettings Settings { get; private set; }
    public MenuSoundService(SoundSettings settings,string packagePath){Settings=settings;Load(packagePath);}
    public void Load(string packagePath)
    {
        lock(_gate){DisposeVoices();_packagePath=packagePath;foreach(var pair in Settings.Mappings){var file=Path.Combine(packagePath,pair.Value);if(File.Exists(file))try{_voices[pair.Key]=new AudioVoice(file,false);}catch{}}}
    }
    public void Play(AudioEvent evt)
    {
        if(!Settings.Enabled||!_voices.TryGetValue(evt,out var voice))return;lock(_gate){foreach(var current in _voices.Values)current.Stop();voice.Play(Math.Clamp(Settings.Volume,0,1));}
    }
    public void StartMusic()
    {
        if(!Settings.MusicEnabled||string.IsNullOrWhiteSpace(Settings.MusicFile)||_packagePath is null||_music is not null)return;var file=Path.Combine(_packagePath,Settings.MusicFile);if(!File.Exists(file))return;try{_music=new AudioVoice(file,true);_music.Play(Math.Clamp(Settings.MusicVolume,0,1));}catch{_music?.Dispose();_music=null;}
    }
    public void StopMusic(){lock(_gate){_music?.Dispose();_music=null;}}
    public void ApplySettings(SoundSettings settings){Settings=settings;if(settings.MusicEnabled){if(_music is null)StartMusic();else _music.SetVolume(Math.Clamp(settings.MusicVolume,0,1));}else StopMusic();}
    private void DisposeVoices(){foreach(var voice in _voices.Values)voice.Dispose();_voices.Clear();StopMusic();}
    public void Dispose(){lock(_gate)DisposeVoices();}

    private sealed class AudioVoice:IDisposable
    {
        private readonly WaveStream _reader;private readonly WaveOut _output;private readonly VolumeSampleProvider _volume;private readonly bool _looping;private bool _disposing;
        public AudioVoice(string path,bool looping){_looping=looping;_reader=Path.GetExtension(path).Equals(".ogg",StringComparison.OrdinalIgnoreCase)?new VorbisWaveReader(path):new AudioFileReader(path);_volume=new VolumeSampleProvider(_reader.ToSampleProvider());_output=new WaveOut{BufferMilliseconds=30,NumberOfBuffers=2};_output.Init(_volume);_output.PlaybackStopped+=OnStopped;}
        public void Play(double volume){_output.Stop();_reader.Position=0;_volume.Volume=(float)volume;_output.Play();}
        public void Stop(){_output.Stop();_reader.Position=0;}
        public void SetVolume(double volume)=>_volume.Volume=(float)volume;
        private void OnStopped(object? sender,StoppedEventArgs e){if(_looping&&!_disposing&&e.Exception is null){_reader.Position=0;_output.Play();}}
        public void Dispose(){_disposing=true;_output.Stop();_output.Dispose();_reader.Dispose();}
    }
}
