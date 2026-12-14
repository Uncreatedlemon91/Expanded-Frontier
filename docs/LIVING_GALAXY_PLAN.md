# Living Galaxy — Implementation Plan

> **Status: implemented.** All five phases are in `game/src/Sim` (`Living.cs`, `World.Captains.cs`, `World.Jobs.cs`,
> `World.News.cs`, `World.Events.cs`), with UI in `DockMenu.cs` (Bar tab, job poster and board log, known prices) and
> `GalaxyMap.cs` (known events). Tests: `tests/Sim.Tests/LivingTests.cs`. Soak runs of 30 in-game days on several seeds
> keep the populations stable (about 16 haulers, 9 pirates, 10 patrols and 3 hunters alive) while captains keep dying and being
> replaced, and markets swing between shortages and gluts without collapsing.

Goal: the player is **not the hero**, and the galaxy is **lived in**. The galaxy runs on persistent people with their own
business. It reacts to what happens in it, whoever did it, and the player learns about it the way anyone would: late, partly, and second-hand.

This plan turns the five recommendations into concrete changes to `game/src/Sim` (plain C#, unit-tested) and the
dock and map screens in `game/src/View`. It fits the M2 "Living sector" milestone (GDD §15) and works with the
current architecture: every system still runs at full detail, so the "abstract" level of detail here is simply
*docked*. A captain who is not flying is a record, not a ship.

---

## Phase 1: Persistent captains (the foundation)

**Problem:** `SpawnNpcsTick` tops each system up to a quota, `TraderArrived` deletes freighters, and
`Market.DriftPerTick` pulls every market back to its target. Nothing anyone does lasts.

**Changes**
- New `Sim/Captains.cs`: `Captain` (name, role, outfit/company, hull, home, credits, kills, trips, renown, bounty,
  caution, state Docked/Flying/Dead) and a `Roster` that owns them.
- Roles: **Hauler** (trading companies), **Pirate** (gangs with lairs), **Patrol** (system patrol command),
  **Hunter** (independent bounty hunters, new `Faction.Hunter`).
- World generation seeds a roster with a short invented past: haulers with dozens of trips, pirates with kills and
  bounties, a feared pirate lord per lawless system, and veteran hunters. The player starts at the bottom.
- A captain launches as a real `Ship` (`Ship.CaptainId`) and returns to being a docked record when they dock or
  reach their lair. Freighters **dock, unload, rest and pick a new trade from where they are**.
- Pirates raid from a lair (pirate den or a hideout asteroid field), sometimes into neighbouring systems, flee
  when hurt, **go home to repair**, and come back. Each kill raises their bounty and renown.
- Patrols serve a tour of duty from their home station, then dock to rest.
- **Losses are real:** a destroyed hauler's captain may escape in a pod and rebuy a ship if they can afford one, or
  die or retire. Replacements are recruited slowly (about one per role per day), so losses are felt for days.
- **Economy conserves:** drift toward targets only remains at core stations (imports from wider human space).
  Border and lawless markets change only through real deliveries. Mining keeps a skeleton-crew floor so the chain can
  restart after a collapse.

## Phase 2: Jobs come from needs, and NPCs compete

**Problem:** `MakeJob` invents four random jobs per station, and they wait for the player.

**Changes**
- Jobs move to one open list, and each job is posted on the boards of stations that would hear about it.
- **Supply runs** are posted when a station runs short of an input (stock below 45% of target) and withdrawn when the
  shortage ends. Delivering real goods actually refills that market.
- **Clear-the-lanes bounties** are posted by the hauling company that lost ships in a system, after
  two or more civilian losses there in three days.
- **Wanted contracts** name a specific pirate captain once they have a record. If someone else kills the target, the
  contract is void for everyone else ("Contract void: Grim Kestrel was killed by Hunter Ines Duarte").
- Courier parcel jobs remain as background mail.
- **NPCs take jobs:** haulers take supply runs, hunters take bounties and wanted contracts. Each board keeps a short
  log ("Taken by Amara Okafor, Okafor Haulage").

## Phase 3: Events on their own clock

- New `Sim/WorldEvents.cs` with three event kinds, started by the simulation and never scaled to the player:
  - **Pirate blockade:** a pirate lord gathers their gang at a gate in a border system for several days. Haulers
    who *know about it* route around. It ends when the leader dies or the time runs out.
  - **Industrial accident:** a station's production stops for a few days, which leads to shortages and supply jobs.
  - **Patrol crackdown:** extra patrols launch and contraband scans run more often in one system.
- **NPC-on-NPC law:** patrols scan NPC freighters too. Some haulers are smugglers. They pay the fine, or the bold
  ones run and become outlaws, which patrols and hunters will engage.

## Phase 4: Information is local, delayed and carried

- New `Sim/News.cs`: one history log (`NewsItem` with day, place, importance). Each station knows only some items
  and knows when it learned them. Stations also keep dated **price reports** of other markets.
- News spreads **on ships**: captains (and players) carry their departure station's news and prices to the next station
  they dock at. Slow background diffusion along hyperlanes (about 1.5 days per jump) stands in for traffic that isn't simulated.
- Haulers decide using what *their station* knows, not the truth. For example, they avoid blockades they have heard of.
- Players learn news when docking ("[Port Asante · 2 days old] …"), hear local distress calls in their own system
  ("Comms: Freighter Marigold-42 is under attack…"), and see **last-known prices with their age** in the market tab.

## Phase 5: The world notices you in proportion

- Player deeds go into the same log as NPC deeds, with the **same importance rules**. Killing a nameless raider is local
  chatter, killing a notorious captain travels.
- **Renown** for captains and players, from the same formulas. A "Notable captains" list in the station bar shows
  where the player ranks.
- **Local memory:** stations in a system remember what the player did there (brought supplies during a shortage,
  killed the raider who hit local haulers, shot up a civilian, or *watched a freighter burn and did nothing*). Dock
  staff mention it the next time the player docks there.

## UI

- Dock menu: a new **Bar** tab (news with age and source, local talk, notable captains, your rank). The **Jobs** tab
  shows who posted each job and who took it. The **Market** tab lists known prices elsewhere with their age.
- Galaxy map: known active events (blockade, accident, crackdown) with the age of the report.

## Saving

`SaveGame` v2 stores the whole living state (roster, news, station knowledge, jobs, events, board logs) and each
player's renown, deeds, news and price intel. Captains in flight at save time reload docked at home. v1 saves still
load, with a newly seeded living state.

## Tests

Unit tests for: roster seeding; freighters that dock and survive; losses that persist and recover slowly; pirates that
go home to repair; supply jobs from shortages and their withdrawal; NPCs taking jobs; voided wanted contracts; news
that reaches a far station only after a delay and via carriers; price reports that age; blockade avoidance by informed
haulers; deeds and local remarks; renown ranking; save/load round-trip of the living state; a long soak run where the
economy and population neither collapse nor explode.
