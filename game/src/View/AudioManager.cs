using System.Linq;
using System.Collections.Generic;
using Godot;

namespace ExpandedFrontier.View;

public enum MusicMood { None, Menu, Explore, Combat }

/// <summary>Cinematic orchestral music by mood with crossfades (GDD §14.1), plus pooled positional and UI sound effects.</summary>
public partial class AudioManager : Node
{
    public static AudioManager Instance { get; private set; }

    // Music by Scott Buckley (CC-BY 4.0, see CREDITS.md). Each track starts, and loops back, at `Start` seconds,
    // so combat cues skip their quiet intros and hit at once.
    static readonly Dictionary<MusicMood, (string Name, float Start)[]> Tracks = new()
    {
        [MusicMood.Menu] = new[] { ("menu_starfire", 0f) },
        [MusicMood.Explore] = new[] { ("explore_aphelion", 0f), ("explore_eclipse", 0f), ("explore_the_vision", 0f), ("explore_chronicle", 55f) },
        [MusicMood.Combat] = new[] { ("combat_pursuit", 5f), ("combat_juggernaut", 20f), ("combat_uprising", 90f), ("combat_ambush", 120f) },
    };

    readonly Dictionary<string, AudioStream> _streams = new();
    readonly Dictionary<string, double> _lastPlayed = new();
    readonly List<AudioStreamPlayer3D> _pool3D = new();
    readonly List<AudioStreamPlayer> _pool2D = new();
    AudioStreamPlayer _musicA, _musicB, _engine;
    int _next3D, _next2D;
    readonly Dictionary<MusicMood, int> _trackIndex = new();
    (MusicMood Mood, string Track) _current;
    string _exploreTrack;
    float _exploreResume;
    MusicMood _mood = MusicMood.None;
    double _clock, _moodHold;
    public float MusicVolumeDb = -8f;

    public override void _Ready()
    {
        Instance = this;
        ProcessMode = ProcessModeEnum.Always;
        _musicA = new AudioStreamPlayer { VolumeDb = -80 };
        _musicB = new AudioStreamPlayer { VolumeDb = -80 };
        _engine = new AudioStreamPlayer { VolumeDb = -80, Stream = Load("engine_loop", loop: true) };
        AddChild(_musicA); AddChild(_musicB); AddChild(_engine);
        for (int i = 0; i < 28; i++)
        {
            var p = new AudioStreamPlayer3D { UnitSize = 40, MaxDistance = 700, AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.InverseDistance };
            AddChild(p); _pool3D.Add(p);
        }
        for (int i = 0; i < 8; i++) { var p = new AudioStreamPlayer(); AddChild(p); _pool2D.Add(p); }
    }

    AudioStream Load(string name, bool loop = false)
    {
        string key = "s:" + name;
        if (_streams.TryGetValue(key, out var s)) return s;
        var path = $"res://assets/audio/sfx/{name}.ogg";
        var stream = GD.Load<AudioStream>(path);
        if (stream is AudioStreamOggVorbis ogg) { ogg = (AudioStreamOggVorbis)ogg.Duplicate(); ogg.Loop = loop; stream = ogg; }
        _streams[key] = stream;
        return stream;
    }

    AudioStream LoadMusic(string name, float loopFrom)
    {
        string key = "m:" + name;
        if (_streams.TryGetValue(key, out var s)) return s;
        var stream = (AudioStreamMP3)GD.Load<AudioStreamMP3>($"res://assets/audio/music/{name}.mp3").Duplicate();
        stream.Loop = true;
        stream.LoopOffset = loopFrom;
        _streams[key] = stream;
        return stream;
    }

    public void SetMood(MusicMood mood)
    {
        // Hold combat music for a while after the fight so it does not flap.
        if (mood == _mood) { if (mood == MusicMood.Combat) _moodHold = 8; return; }
        if (_mood == MusicMood.Combat && mood == MusicMood.Explore && _moodHold > 0) return;
        _mood = mood;
        _moodHold = mood == MusicMood.Combat ? 8 : 0;
        if (mood == MusicMood.None) return;
        // Remember where the outgoing exploration track was, so it picks up again after a fight.
        if (_current.Mood == MusicMood.Explore && _musicA.Playing) _exploreResume = _musicA.GetPlaybackPosition();

        var list = Tracks[mood];
        string track; float start, from;
        if (mood == MusicMood.Explore && _exploreTrack != null)
        {
            (track, start) = list.First(t => t.Name == _exploreTrack);
            from = _exploreResume;
        }
        else
        {
            int i = _trackIndex.GetValueOrDefault(mood);
            _trackIndex[mood] = i + 1;
            (track, start) = list[i % list.Length];
            from = start;
        }
        if (mood == MusicMood.Explore) _exploreTrack = track;
        // Move on to the next exploration piece once the current one has played through.
        if (mood == MusicMood.Explore && from > ((AudioStreamMP3)LoadMusic(track, start)).GetLength() - 20)
        {
            int i = _trackIndex.GetValueOrDefault(mood);
            _trackIndex[mood] = i + 1;
            (track, start) = list[i % list.Length];
            from = start;
            _exploreTrack = track;
        }
        _current = (mood, track);
        (_musicA, _musicB) = (_musicB, _musicA);   // A becomes the incoming track
        _musicA.Stream = LoadMusic(track, start);
        _musicA.VolumeDb = -40;
        _musicA.Play(from);
        GD.Print($"[music] {mood}: {track} from {from:0}s ({((AudioStreamMP3)_musicA.Stream).GetLength():0}s long)");
    }

    public void SetEngine(float thrust, bool active)
    {
        float target = active ? Mathf.Lerp(-30f, -14f, Mathf.Clamp(thrust, 0, 1.5f) / 1.5f) : -80f;
        if (active && !_engine.Playing) _engine.Play();
        _engine.VolumeDb = Mathf.Lerp(_engine.VolumeDb, target, 0.1f);
        _engine.PitchScale = 0.8f + Mathf.Clamp(thrust, 0, 1.5f) * 0.25f;
        if (!active && _engine.VolumeDb < -70 && _engine.Playing) _engine.Stop();
    }

    public override void _Process(double delta)
    {
        _clock += delta;
        if (_moodHold > 0) _moodHold -= delta;
        float target = _mood == MusicMood.None ? -80f : (_mood == MusicMood.Combat ? MusicVolumeDb + 1 : MusicVolumeDb);
        _musicA.VolumeDb = Mathf.MoveToward(_musicA.VolumeDb, target, (float)delta * 18f);
        _musicB.VolumeDb = Mathf.MoveToward(_musicB.VolumeDb, -80f, (float)delta * 22f);
        if (_musicB.VolumeDb <= -79 && _musicB.Playing) _musicB.Stop();
    }

    /// <summary>Positional effect. <paramref name="minInterval"/> stops rapid-fire weapons from stacking into noise.</summary>
    public void Play3D(string name, Vector3 pos, float volumeDb = 0, float pitch = 1, float minInterval = 0.05f)
    {
        if (_lastPlayed.TryGetValue(name, out var t) && _clock - t < minInterval) return;
        _lastPlayed[name] = _clock;
        var p = _pool3D[_next3D++ % _pool3D.Count];
        p.Stream = Load(name);
        p.GlobalPosition = pos;
        p.VolumeDb = volumeDb;
        p.PitchScale = pitch * (float)GD.RandRange(0.94, 1.06);
        p.Play();
    }

    public void PlayUi(string name, float volumeDb = -4)
    {
        var p = _pool2D[_next2D++ % _pool2D.Count];
        p.Stream = Load(name);
        p.VolumeDb = volumeDb;
        p.Play();
    }
}
