using System;
using System.Collections.Generic;

namespace ExpandedFrontier.Sim;

public enum JobKind : byte { Delivery = 0, Bounty = 1, Supply = 2, Wanted = 3 }

public sealed class Job
{
    public int Id;
    public JobKind Kind;
    public int OriginStationId;
    public int TargetStationId = -1;    // delivery destination
    public int TargetSystemId = -1;     // bounty hunting ground
    public int Amount;                  // parcels to carry, or pirates to destroy
    public int Progress;
    public int Reward;
    public float DeadlineDay;
    public string Title;
    public string Poster;               // who is paying: a quartermaster, a hauling company, a patrol command
    public string Good;                 // supply runs: what to bring
    public int TargetCaptainId = -1;    // wanted contracts: who
    public List<int> Boards = new();    // stations whose job board shows it
    public float PostedDay;
    public bool Urgent;                 // supply runs: the shortage was severe when posted
}

public sealed class Player
{
    public int Id;
    public string Name;
    public int Credits = Defs.StartingCredits;
    public Ship Ship;
    public int DockedStationId = -1;     // -1 = in space
    public int HomeStationId;            // respawn point: last station docked at
    public bool Dead;
    public float RespawnTimer;
    public bool Connected = true;
    public int Bounty;                   // credits paid to whoever destroys this captain (crimes)
    public List<Job> Jobs = new();
    public Dictionary<int, float> Wanted = new();   // systemId -> seconds remaining
    public List<string> PendingMessages = new();
    public int Kills, Deaths;
    public int Renown;                   // same scale as NPC captains: the player starts unknown
    public Knowledge Intel = new();      // news heard and prices seen, with dates
    public List<Deed> Deeds = new();     // what the locals remember

    public bool IsDocked => DockedStationId >= 0;
    public bool IsWanted(int systemId) => Wanted.TryGetValue(systemId, out var t) && t > 0;

    public void Message(string text)
    {
        PendingMessages.Add(text);
        if (PendingMessages.Count > 40) PendingMessages.RemoveAt(0);
    }
}
