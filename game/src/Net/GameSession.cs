using System;
using System.Collections.Generic;
using System.Linq;
using ExpandedFrontier.Sim;
using Godot;

namespace ExpandedFrontier.Net;

/// <summary>
/// Owns the connection. On the host it also owns the authoritative <see cref="World"/>:
/// clients send inputs and commands, the host simulates and replies with snapshots (GDD §13).
/// Solo play is a host with no remote peers, so it runs exactly the same code.
/// </summary>
public partial class GameSession : Node
{
    public const int DefaultPort = 24680;
    public const int ProtocolVersion = 3;
    public const int MaxPlayers = 8;
    const float ViewInterval = 0.2f;
    const float AutosaveInterval = 120f;

    public bool IsHost { get; private set; }
    public bool IsDedicated { get; private set; }
    public bool IsActive => IsHost || _clientConnected;
    public World World { get; private set; }          // host only
    public Galaxy Galaxy { get; private set; }
    public int LocalPlayerId { get; private set; } = -1;
    public bool Paused { get; set; }
    public int RemotePeerCount => _peerToPlayer.Count;
    public string SavePath { get; set; } = "user://saves/galaxy.json";

    public event Action Connected;
    public event Action<string> Disconnected;
    public event Action<SystemSnapshot> SnapshotReceived;
    public event Action<PlayerView> ViewReceived;

    readonly Dictionary<long, int> _peerToPlayer = new();
    readonly HashSet<int> _dirtyViews = new();
    SaveGame _save;
    ENetMultiplayerPeer _peer;
    string _localName;
    bool _clientConnected;
    double _acc, _viewTimer, _autosaveTimer;

    // ------------------------------------------------------------------ Lifecycle

    public override void _Ready()
    {
        Multiplayer.PeerConnected += OnPeerConnected;
        Multiplayer.PeerDisconnected += OnPeerDisconnected;
        Multiplayer.ConnectedToServer += OnConnectedToServer;
        Multiplayer.ConnectionFailed += () => Fail("Could not connect to the host.");
        Multiplayer.ServerDisconnected += () => Fail("The host closed the connection.");
    }

    /// <summary>Starts a host. <paramref name="save"/> continues a saved galaxy; otherwise a new one is made from <paramref name="seed"/>.</summary>
    public string Host(int port, ulong seed, SaveGame save, string localName, bool dedicated, bool openPort = true)
    {
        Leave();
        _save = save;
        World = save != null ? save.ToWorld() : World.Create(seed);
        Galaxy = World.Galaxy;
        IsHost = true;
        IsDedicated = dedicated;
        _localName = localName;

        if (openPort)
        {
            _peer = new ENetMultiplayerPeer();
            var err = _peer.CreateServer(port, MaxPlayers);
            if (err != Error.Ok)
            {
                if (dedicated) { Leave(); return $"Could not open port {port}: {err}"; }
                GD.PushWarning($"Port {port} unavailable ({err}); continuing as a solo game.");
                _peer = null;
            }
            else Multiplayer.MultiplayerPeer = _peer;
        }

        if (!dedicated)
        {
            LocalPlayerId = JoinPlayer(localName).Id;
            _dirtyViews.Add(LocalPlayerId);
        }
        GD.Print($"[host] galaxy seed {World.Galaxy.Seed}, listening on {port}: {_peer != null}");
        Connected?.Invoke();
        return null;
    }

    public string Join(string address, int port, string name)
    {
        Leave();
        _localName = name;
        _peer = new ENetMultiplayerPeer();
        var err = _peer.CreateClient(address, port);
        if (err != Error.Ok) { _peer = null; return $"Could not start connection: {err}"; }
        Multiplayer.MultiplayerPeer = _peer;
        return null;
    }

    public void Leave()
    {
        if (IsHost && World != null) SaveNow();
        if (_peer != null)
        {
            _peer.Close();
            Multiplayer.MultiplayerPeer = new OfflineMultiplayerPeer();
        }
        _peer = null;
        World = null;
        Galaxy = null;
        IsHost = false;
        IsDedicated = false;
        _clientConnected = false;
        LocalPlayerId = -1;
        Paused = false;
        _peerToPlayer.Clear();
        _dirtyViews.Clear();
    }

    void Fail(string reason)
    {
        bool was = IsActive || _peer != null;
        _clientConnected = false;
        if (_peer != null) { _peer.Close(); Multiplayer.MultiplayerPeer = new OfflineMultiplayerPeer(); _peer = null; }
        Galaxy = null;
        LocalPlayerId = -1;
        if (was) Disconnected?.Invoke(reason);
    }

    // ------------------------------------------------------------------ Host loop

    public override void _PhysicsProcess(double delta)
    {
        if (!IsHost || World == null) return;
        bool solo = RemotePeerCount == 0 && !IsDedicated;
        if (Paused && solo) return;   // GDD §6.4: pause only in solo play

        _acc += delta;
        int steps = 0;
        while (_acc >= World.FixedDt && steps < 5)
        {
            _acc -= World.FixedDt;
            World.Step(World.FixedDt);
            steps++;
            BroadcastSnapshots();
        }
        if (steps == 5) _acc = 0;   // don't spiral if the machine can't keep up

        _viewTimer -= delta;
        if (_viewTimer <= 0)
        {
            _viewTimer = ViewInterval;
            foreach (var p in World.Players.Values) if (p.Connected) _dirtyViews.Add(p.Id);
        }
        foreach (var pid in _dirtyViews) SendView(pid);
        _dirtyViews.Clear();

        _autosaveTimer += delta;
        if (_autosaveTimer > AutosaveInterval) { _autosaveTimer = 0; SaveNow(); }
    }

    void BroadcastSnapshots()
    {
        var bySystem = new Dictionary<int, List<Player>>();
        foreach (var p in World.Players.Values)
        {
            if (!p.Connected) continue;
            if (!bySystem.TryGetValue(p.Ship.SystemId, out var list)) bySystem[p.Ship.SystemId] = list = new List<Player>();
            list.Add(p);
        }
        foreach (var (sysId, players) in bySystem)
        {
            var snap = SystemSnapshot.Build(World, World.Systems[sysId]);
            byte[] bytes = null;
            foreach (var p in players)
            {
                if (p.Id == LocalPlayerId) { SnapshotReceived?.Invoke(snap); continue; }
                var peer = PeerOf(p.Id);
                if (peer == 0) continue;
                bytes ??= snap.Serialize();
                RpcId(peer, MethodName.RpcSnapshot, bytes);
            }
        }
        foreach (var sys in World.Systems.Values) sys.Events.Clear();
    }

    void SendView(int playerId)
    {
        if (!World.Players.TryGetValue(playerId, out var p) || !p.Connected) return;
        var view = PlayerView.Build(World, p);
        if (playerId == LocalPlayerId) { ViewReceived?.Invoke(view); return; }
        var peer = PeerOf(playerId);
        if (peer != 0) RpcId(peer, MethodName.RpcView, view.ToJson());
    }

    long PeerOf(int playerId)
    {
        foreach (var (peer, pid) in _peerToPlayer) if (pid == playerId) return peer;
        return 0;
    }

    Player JoinPlayer(string name)
    {
        var existing = World.Players.Values.FirstOrDefault(p => p.Name == name);
        if (existing != null)
        {
            World.SetConnected(existing.Id, true);
            existing.Message($"Welcome back, Captain {name}.");
            return existing;
        }
        var saved = _save?.Players.FirstOrDefault(p => p.Name == name);
        if (saved != null) return SaveGame.Restore(World, saved);
        return World.AddPlayer(name);
    }

    public void SaveNow()
    {
        if (!IsHost || World == null) return;
        var save = SaveGame.From(World);
        // Keep captains from the loaded save who have not rejoined this session.
        if (_save != null)
            foreach (var sp in _save.Players)
                if (save.Players.All(x => x.Name != sp.Name)) save.Players.Add(sp);
        DirAccess.MakeDirRecursiveAbsolute(ProjectSettings.GlobalizePath(SavePath.GetBaseDir()));
        using var f = FileAccess.Open(SavePath, FileAccess.ModeFlags.Write);
        if (f == null) { GD.PushError($"Could not write save: {FileAccess.GetOpenError()}"); return; }
        f.StoreString(save.ToJson());
        GD.Print($"[host] saved galaxy to {ProjectSettings.GlobalizePath(SavePath)}");
    }

    public static SaveGame LoadSave(string path)
    {
        if (!FileAccess.FileExists(path)) return null;
        using var f = FileAccess.Open(path, FileAccess.ModeFlags.Read);
        try { return SaveGame.FromJson(f.GetAsText()); }
        catch (Exception e) { GD.PushError($"Save is unreadable: {e.Message}"); return null; }
    }

    // ------------------------------------------------------------------ Local player actions

    public void SendInput(ShipInput input)
    {
        if (IsHost) { if (LocalPlayerId >= 0) World.SetInput(LocalPlayerId, input); return; }
        if (!_clientConnected) return;
        int flags = (input.Fire ? 1 : 0) | (input.Boost ? 2 : 0);
        RpcId(1, MethodName.RpcInput, input.Throttle, input.Strafe, input.Aim.X, input.Aim.Y, flags);
    }

    public void SendCommand(Command c)
    {
        if (IsHost)
        {
            if (LocalPlayerId < 0) return;
            World.HandleCommand(LocalPlayerId, c);
            _dirtyViews.Add(LocalPlayerId);
            return;
        }
        if (_clientConnected) RpcId(1, MethodName.RpcCommand, (int)c.Type, c.Arg ?? "", c.A, c.B);
    }

    // ------------------------------------------------------------------ Connection events

    void OnPeerConnected(long id)
    {
        if (IsHost) GD.Print($"[host] peer {id} connected, waiting for hello");
    }

    void OnPeerDisconnected(long id)
    {
        if (!IsHost || !_peerToPlayer.TryGetValue(id, out var pid)) return;
        _peerToPlayer.Remove(id);
        World.SetConnected(pid, false);
        var name = World.Players[pid].Name;
        foreach (var p in World.Players.Values) if (p.Connected) p.Message($"{name} left the galaxy.");
        GD.Print($"[host] {name} disconnected");
    }

    void OnConnectedToServer()
    {
        RpcId(1, MethodName.RpcHello, _localName, ProtocolVersion, Galaxy.GeneratorVersion);
    }

    // ------------------------------------------------------------------ RPCs: client -> host

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void RpcHello(string name, int protocol, int generator)
    {
        if (!IsHost) return;
        long peer = Multiplayer.GetRemoteSenderId();
        name = (name ?? "").StripEdges();
        if (name.Length == 0) name = $"Captain {peer % 1000}";
        if (name.Length > 24) name = name[..24];
        string reject = null;
        if (protocol != ProtocolVersion || generator != Galaxy.GeneratorVersion) reject = "Game version mismatch with the host.";
        else if (World.Players.Values.Any(p => p.Name == name && p.Connected)) reject = $"A captain named {name} is already flying here.";
        if (reject != null)
        {
            RpcId(peer, MethodName.RpcRejected, reject);
            return;
        }
        var player = JoinPlayer(name);
        _peerToPlayer[peer] = player.Id;
        foreach (var p in World.Players.Values) if (p.Connected && p.Id != player.Id) p.Message($"{name} joined the galaxy.");
        RpcId(peer, MethodName.RpcWelcome, player.Id, (long)World.Galaxy.Seed);
        _dirtyViews.Add(player.Id);
        GD.Print($"[host] {name} joined as player {player.Id}");
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered, TransferChannel = 2)]
    void RpcInput(float throttle, float strafe, float ax, float ay, int flags)
    {
        if (!IsHost || !_peerToPlayer.TryGetValue(Multiplayer.GetRemoteSenderId(), out var pid)) return;
        if (!float.IsFinite(throttle) || !float.IsFinite(strafe) || !float.IsFinite(ax) || !float.IsFinite(ay)) return;
        World.SetInput(pid, new ShipInput
        {
            Throttle = throttle, Strafe = strafe, Aim = new System.Numerics.Vector2(ax, ay),
            Fire = (flags & 1) != 0, Boost = (flags & 2) != 0,
        });
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void RpcCommand(int type, string arg, int a, int b)
    {
        if (!IsHost || !_peerToPlayer.TryGetValue(Multiplayer.GetRemoteSenderId(), out var pid)) return;
        if (!Enum.IsDefined(typeof(CommandType), (byte)type)) return;
        World.HandleCommand(pid, new Command((CommandType)type, arg, a, b));
        _dirtyViews.Add(pid);
    }

    // ------------------------------------------------------------------ RPCs: host -> client

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void RpcWelcome(int playerId, long seed)
    {
        LocalPlayerId = playerId;
        Galaxy = Galaxy.Generate((ulong)seed);
        _clientConnected = true;
        GD.Print($"[client] joined as player {playerId}, galaxy seed {seed}");
        Connected?.Invoke();
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void RpcRejected(string reason) => Fail(reason);

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.UnreliableOrdered, TransferChannel = 1)]
    void RpcSnapshot(byte[] data)
    {
        if (!_clientConnected) return;
        SnapshotReceived?.Invoke(SystemSnapshot.Deserialize(data));
    }

    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void RpcView(string json)
    {
        if (!_clientConnected) return;
        ViewReceived?.Invoke(PlayerView.FromJson(json));
    }
}
