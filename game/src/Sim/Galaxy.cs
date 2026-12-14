using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace ExpandedFrontier.Sim;

/// <summary>Small deterministic RNG (SplitMix64) so every machine generates the same galaxy from a seed.</summary>
public sealed class Rng
{
    ulong _s;
    public Rng(ulong seed) { _s = seed ^ 0x9E3779B97F4A7C15UL; }
    public ulong NextU64()
    {
        ulong z = (_s += 0x9E3779B97F4A7C15UL);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
    public float NextFloat() => (NextU64() >> 40) / (float)(1UL << 24);
    public float Range(float a, float b) => a + (b - a) * NextFloat();
    public int Next(int maxExclusive) => (int)(NextU64() % (ulong)maxExclusive);
    public int Range(int a, int bExclusive) => a + Next(bExclusive - a);
    public T Pick<T>(IList<T> list) => list[Next(list.Count)];
    public bool Chance(float p) => NextFloat() < p;
    public Vector2 InCircle(float r)
    {
        float a = Range(0, MathF.Tau), d = MathF.Sqrt(NextFloat()) * r;
        return new Vector2(MathF.Cos(a) * d, MathF.Sin(a) * d);
    }
}

public sealed class Planet
{
    public string Name;
    public Vector2 Position;
    public float Radius;
    public uint Color;      // 0xRRGGBB
    public bool Ringed;
}

public sealed class Station
{
    public int Id;
    public string Name;
    public string TypeId;
    public int SystemId;
    public Vector2 Position;
    public StationTypeDef Type => Defs.StationTypeById[TypeId];
}

public sealed class Gate
{
    public int Id;
    public int SystemId;
    public int TargetSystemId;
    public Vector2 Position;
}

public sealed class AsteroidField
{
    public Vector2 Center;
    public float Radius;
    public int Count;
    public int Seed;
}

public sealed class StarSystem
{
    public int Id;
    public string Name;
    public Security Security;
    public Vector2 MapPosition;            // position on the galaxy map
    public uint StarColor;
    public float StarRadius;
    public List<Planet> Planets = new();
    public List<Station> Stations = new();
    public List<Gate> Gates = new();
    public List<AsteroidField> Asteroids = new();

    List<Rock> _rocks;
    /// <summary>
    /// Every asteroid in the system, solid for collisions (GDD §8.1). Derived from the field seeds, so it is identical
    /// on every machine. Rocks that would block a station or gate approach are left out.
    /// </summary>
    public List<Rock> Rocks => _rocks ??= BuildRocks();

    List<Rock> BuildRocks()
    {
        var list = new List<Rock>();
        foreach (var field in Asteroids)
        {
            var rng = new Rng((ulong)field.Seed);
            for (int shape = 0; shape < 3; shape++)
            {
                int count = field.Count / 3 + 1;
                for (int i = 0; i < count; i++)
                {
                    var rock = new Rock
                    {
                        Shape = shape,
                        Pos = field.Center + rng.InCircle(field.Radius),
                        Size = rng.Range(1.2f, 5.5f),
                        Axis = new Vector3(rng.NextFloat() + 0.01f, rng.NextFloat(), rng.NextFloat()),
                        Angle = rng.Range(0, 6.28f),
                        Depth = rng.Range(-4f, 2f),
                    };
                    rock.Radius = rock.Size * 0.85f;
                    bool blocks = Stations.Any(st => Vector2.Distance(st.Position, rock.Pos) < 36 + rock.Radius)
                               || Gates.Any(g => Vector2.Distance(g.Position, rock.Pos) < 40 + rock.Radius);
                    if (!blocks) list.Add(rock);
                }
            }
        }
        return list;
    }
}

/// <summary>One asteroid: where it is, how big, and how the view should orient it.</summary>
public sealed class Rock
{
    public int Shape;
    public Vector2 Pos;
    public float Size, Radius, Angle, Depth;
    public Vector3 Axis;
}

/// <summary>The static layout of the galaxy. Regenerated identically from the seed on every machine.</summary>
public sealed class Galaxy
{
    public const int GeneratorVersion = 1;
    public const float SystemRadius = 560f;

    public ulong Seed;
    public List<StarSystem> Systems = new();
    public List<Station> Stations = new();
    public List<Gate> Gates = new();
    public List<(int A, int B)> Lanes = new();

    public Station StationById(int id) => Stations[id];
    public Gate GateById(int id) => Gates[id];

    static readonly string[] SystemNames =
    {
        "Nova Kyoto", "Asante", "Valparaiso", "Tir Lanna", "Novgorod", "Kalinda", "Mbeya", "Sigurd",
        "Ishtar", "Cuzco", "Avalon", "Samarkand", "Xian Ming", "Ostrava", "Abeokuta", "Tikal",
        "Kerala", "Isfahan", "Lindisfarne", "Zanzibar",
    };

    static readonly string[] StationPrefixes = { "Port", "Fort", "Haven", "Bastion", "Station", "Outpost", "Citadel", "Anchorage" };
    static readonly string[] PlanetSuffixes = { "Prime", "II", "III", "IV", "V", "Minor", "Major" };

    static readonly uint[] StarColors = { 0xFFE7B0, 0xFFF6E0, 0xFFC27A, 0xBFD6FF, 0xFF9F6B };
    static readonly uint[] PlanetColors = { 0x5C7FA8, 0xB98A5E, 0x7DA35B, 0xC9C2B2, 0x9E5B4A, 0x6A9FA0, 0xD6B46A, 0x8C7BB0 };

    /// <summary>Station types per system, in order: the MVP sector is hand-designed so the economy has every link.</summary>
    static readonly (Security sec, string[] stations)[] Layout =
    {
        (Security.Core,    new[] { "capital", "agri" }),
        (Security.Core,    new[] { "industrial" }),
        (Security.Border,  new[] { "refinery", "mining" }),
        (Security.Border,  new[] { "agri", "mining" }),
        (Security.Lawless, new[] { "mining" }),
        (Security.Lawless, new[] { "den" }),
    };

    public static Galaxy Generate(ulong seed)
    {
        var rng = new Rng(seed);
        var g = new Galaxy { Seed = seed };
        var names = SystemNames.OrderBy(_ => rng.NextU64()).ToList();

        // Lay systems out roughly along a line from core to frontier, with jitter.
        for (int i = 0; i < Layout.Length; i++)
        {
            var (sec, stationTypes) = Layout[i];
            var sys = new StarSystem
            {
                Id = i,
                Name = names[i],
                Security = sec,
                MapPosition = new Vector2(i * 1.0f + rng.Range(-0.15f, 0.15f), (i % 2 == 0 ? -0.6f : 0.6f) + rng.Range(-0.35f, 0.35f)),
                StarColor = rng.Pick(StarColors),
                StarRadius = rng.Range(18f, 30f),
            };

            int planetCount = rng.Range(2, 5);
            float orbit = 120;
            for (int p = 0; p < planetCount; p++)
            {
                orbit += rng.Range(60, 120);
                float ang = rng.Range(0, MathF.Tau);
                sys.Planets.Add(new Planet
                {
                    Name = $"{sys.Name} {PlanetSuffixes[p % PlanetSuffixes.Length]}",
                    Position = new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * orbit,
                    Radius = rng.Range(7f, 16f),
                    Color = rng.Pick(PlanetColors),
                    Ringed = rng.Chance(0.3f),
                });
            }

            foreach (var type in stationTypes)
            {
                var host = sys.Planets[sys.Stations.Count % sys.Planets.Count];
                var dir = Vector2.Normalize(host.Position);
                var tangent = new Vector2(-dir.Y, dir.X);
                var st = new Station
                {
                    Id = g.Stations.Count,
                    SystemId = i,
                    TypeId = type,
                    Name = type == "den" ? $"{rng.Pick(new[] { "Black", "Red", "Rust", "Hollow" })} Harbor"
                                         : $"{rng.Pick(StationPrefixes)} {host.Name.Split(' ')[0]}{(sys.Stations.Count > 0 ? " " + (char)('A' + sys.Stations.Count) : "")}",
                    Position = host.Position + tangent * (host.Radius + 26f) - dir * 8f,
                };
                sys.Stations.Add(st);
                g.Stations.Add(st);
            }

            int fields = rng.Range(1, 3) + (stationTypes.Contains("mining") ? 1 : 0);
            for (int f = 0; f < fields; f++)
            {
                sys.Asteroids.Add(new AsteroidField
                {
                    Center = rng.InCircle(380),
                    Radius = rng.Range(45, 80),
                    Count = rng.Range(18, 34),
                    Seed = (int)(rng.NextU64() & 0x7FFFFFFF),
                });
            }
            g.Systems.Add(sys);
        }

        // Lanes: a chain from core to frontier plus a couple of shortcuts.
        for (int i = 0; i + 1 < g.Systems.Count; i++) g.Lanes.Add((i, i + 1));
        g.Lanes.Add((0, 2));
        g.Lanes.Add((3, 5));

        foreach (var (a, b) in g.Lanes)
        {
            AddGate(g, a, b);
            AddGate(g, b, a);
        }
        return g;
    }

    static void AddGate(Galaxy g, int from, int to)
    {
        var sa = g.Systems[from];
        var sb = g.Systems[to];
        var dir = Vector2.Normalize(sb.MapPosition - sa.MapPosition);
        var gate = new Gate { Id = g.Gates.Count, SystemId = from, TargetSystemId = to, Position = dir * (SystemRadius - 60f) };
        sa.Gates.Add(gate);
        g.Gates.Add(gate);
    }

    public Gate GateTo(int fromSystem, int toSystem) => Systems[fromSystem].Gates.First(x => x.TargetSystemId == toSystem);

    /// <summary>
    /// Shortest route by jumps (breadth-first). Returns the list of systems after <paramref name="from"/>, never passing
    /// through a system in <paramref name="avoid"/>. Empty when there is no such route.
    /// </summary>
    public List<int> Route(int from, int to, ISet<int> avoid = null)
    {
        var prev = new Dictionary<int, int> { [from] = -1 };
        var q = new Queue<int>();
        q.Enqueue(from);
        while (q.Count > 0)
        {
            int s = q.Dequeue();
            if (s == to) break;
            foreach (var gt in Systems[s].Gates)
            {
                if (avoid != null && avoid.Contains(gt.TargetSystemId) && gt.TargetSystemId != to) continue;
                if (prev.TryAdd(gt.TargetSystemId, s)) q.Enqueue(gt.TargetSystemId);
            }
        }
        var path = new List<int>();
        if (!prev.ContainsKey(to)) return path;
        for (int s = to; s != from; s = prev[s]) path.Add(s);
        path.Reverse();
        return path;
    }
}
