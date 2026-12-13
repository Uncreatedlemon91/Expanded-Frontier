using System.Collections.Generic;
using Godot;

namespace ExpandedFrontier.View;

public enum MusicMood { None, Menu, Explore, Combat }

/// <summary>Orchestral music by mood with crossfades (GDD §14.1), plus pooled positional and UI sound effects.</summary>
public partial class AudioManager : Node
{
    public static AudioManager Instance { get; private set; }

    static readonly Dictionary<MusicMood, string[]> Tracks = new()
    {
        [MusicMood.Menu] = new[] { "menu_destiny" },
        [MusicMood.Explore] = new[] { "explore_daybreak", "explore_familiar_roads" },
        [MusicMood.Combat] = new[] { "combat_defiance", "combat_retribution" },
    };

    readonly Dictionary<string, AudioStream> _streams = new();
    readonly Dictionary<string, double> _lastPlayed = new();
    readonly List<AudioStreamPlayer3D> _pool3D = new();
    readonly List<AudioStreamPlayer> _pool2D = new();
    AudioStreamPlayer _musicA, _musicB, _engine;
    int _next3D, _next2D, _trackIndex;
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

    AudioStream Load(string name, bool loop = false, bool music = false)
    {
        string key = (music ? "m:" : "s:") + name;
        if (_streams.TryGetValue(key, out var s)) return s;
        var path = music ? $"res://assets/audio/music/{name}.ogg" : $"res://assets/audio/sfx/{name}.ogg";
        var stream = GD.Load<AudioStream>(path);
        if (stream is AudioStreamOggVorbis ogg) { ogg = (AudioStreamOggVorbis)ogg.Duplicate(); ogg.Loop = loop; stream = ogg; }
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
        var list = Tracks[mood];
        var track = list[_trackIndex++ % list.Length];
        (_musicA, _musicB) = (_musicB, _musicA);   // A becomes the incoming track
        _musicA.Stream = Load(track, loop: true, music: true);
        _musicA.VolumeDb = -40;
        _musicA.Play();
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
