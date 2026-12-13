# Expanded Frontier — Game Design Document (v0.1)

> Status: first draft. Built from the initial design Q&A, so every section is open to revision.
> Decisions marked **[Decided]** came straight from the Q&A. Items marked **[Proposed]** are suggested defaults that still need sign-off. Questions still to answer are collected in §16.

---

## 1. Vision

**One-line pitch:** A space-opera sandbox where you start as one captain on the edge of human space. A galaxy with centuries of simulated history keeps changing around you. Through your own actions you can grow from a lone ship into an admiral, a ruler or the founder of a new power.

**Pillars**

1. **A living, remembered galaxy.** Factions, people, economies and borders change on their own. The history is real: it was simulated, not written as flavour text.
2. **Build up from nothing.** Start with one ship. Grow into fleets, stations, officers and territory.
3. **Player agency.** Wars, shortages, discoveries and political shifts all react to what players do. The galaxy remembers it.
4. **The frontier keeps moving.** Uncharted space at the edge is surveyed, claimed and settled during play by players and NPCs alike.
5. **Better together.** Co-op for small groups who share one evolving galaxy. Solo play is a one-player game of the same thing.

**Genre:** real-time action space sandbox with a deep simulation layer.
**Tone:** space opera with a grand scale, great powers, adventure and intrigue. **Humans only.** Every faction is human. The only "alien" mysteries are relics of a lost earlier human expansion.

**Reference points (for feel, not to copy):** the sandbox career and faction play of Starsector and Mount & Blade, the generated history of Dwarf Fortress, and the readable top-down arcade combat of twin-stick and ARPG-style space shooters.

---

## 2. Platform & Technology

| Item | Decision |
|---|---|
| Platform | PC (Windows / Linux; macOS if practical) **[Decided]** |
| Engine | Godot 4 **[Decided]** |
| Language | **C# (.NET build of Godot 4)** **[Decided — recommended]** |
| Presentation | 3D rendered, gameplay locked to a 2D plane **[Decided]** |
| Art style | Stylised low-poly **[Decided]** |
| Input | Mouse + keyboard **and** gamepad from the start **[Decided]** |
| Multiplayer | Small sessions (2–8 players), co-op only **[Decided]** |

**Why C#:** the history simulation (centuries of years at world generation) and the production-chain economy are the most performance-sensitive and logic-heavy parts of the game. C# gives better runtime speed than GDScript, strong typing for large data models, and good tooling for unit tests. Godot's high-level multiplayer API (RPCs, `MultiplayerSynchronizer`) works from C#.

**Architecture principle [Proposed]:** keep the **simulation** (galaxy, factions, economy, history, characters) as plain C# with no engine dependencies, separate from the **presentation** (Godot scenes, nodes, rendering). Benefits:
- the simulation can run headless (dedicated server, world-gen, tests)
- it is deterministic and easy to test
- the server is authoritative and clients only render

---

## 3. Player Fantasy & Role

- The player is a **captain**. There are **no captain stats or skill trees** **[Decided]**. A player's power comes from their **ships, wealth, crew and officers, assets and reputation**.
- **Sandbox, no fixed main story.** The player picks their own path:
  - **Trader / hauler**
  - **Mercenary / bounty hunter**
  - **Miner / salvager**
  - **Explorer / surveyor**
  - **Leader:** either **rise inside an existing faction** (commissioned officer → admiral → governor → possibly ruler) or **found a new faction** once they hold territory **[Decided]**.
- Careers are not classes. A player can mix them freely.

---

## 4. Core Gameplay Loops

**Moment-to-moment (seconds):** fly, aim, fight, mine, scan, dock.

**Short loop (minutes):** take a job or spot an opportunity → travel through hyperlanes → do the activity → return or sell → get paid and gain reputation.

**Mid loop (hours):** upgrade or buy ships → hire officers and crew → build a small fleet → build a first outpost → take on harder or larger opportunities (wars, frontier claims, trade routes).

**Long loop (tens of hours):** become a power: own stations and income, command fleets, shape a war's outcome, climb a faction's ranks or found a faction, and leave a legacy recorded in galactic history.

**World loop (always running):** the simulation advances. Factions trade, fight, expand into the frontier and suffer events. Prices, borders, jobs and dangers change, which creates new opportunities for players.

---

## 5. The Galaxy

### 5.1 Structure **[Decided]**
- **Star systems connected by hyperlanes.** Inside a system the player flies freely on the 2D plane. Moving between systems means jumping along a hyperlane.
- **Size:** medium, about **100–200 systems** in total, including unexplored frontier.

### 5.2 Inside a system [Proposed]
- Star(s), planets, moons, asteroid fields, stations, jump points (one per connected hyperlane), and possibly anomalies, derelicts or ruins.
- Systems are large enough that travel takes a little time but not so large that it is tedious. In-system **cruise/supercruise** mode moves quickly between points of interest. You cannot fight in cruise mode, and hostile ships can interdict you out of it.

### 5.3 Hyperlane travel [Proposed]
- Jumping happens from a system's jump point. It takes a short real-time transition, a few seconds with an effect and a loading screen if needed.
- Some lanes are **unstable, hidden or need a better drive**. This gives exploration a progression gate without captain stats.

### 5.4 The Frontier **[Decided: unexplored space grows]**
- Charted human space is surrounded by uncharted systems.
- Uncharted systems are **unknown on the map** until someone (a player or an NPC survey fleet) scouts them.
- Once charted, systems can be **claimed and settled**. NPC factions run their own expansion programs, so a **colonisation race** really happens.
- Frontier content: **habitable worlds, ancient human ruins, anomalies and hazards, rare resources** **[Decided]**.
- **[Proposed]** The outermost edge stays unreachable or uncharted until certain discoveries (e.g. ruin tech that unlocks new drives) push the frontier out further. This keeps "expanding" true for the whole campaign.

---

## 6. World Generation & Simulated History

### 6.1 World generation **[Decided: simulate centuries first]**
At new-game time, the generator:
1. Creates the galaxy layout: systems, hyperlanes, planets, resources, the frontier boundary, ancient ruin sites.
2. Seeds **4–6 major human factions** from templates (see §7), plus minor factions such as pirates, independents and corporations.
3. **Runs the history simulation for a few hundred in-game years** in a fast, abstract mode. During this, factions expand, fight, trade, rise and fall, and characters are born, gain power and die.
4. Records everything into the **history log**: events, wars, treaties, characters, founding and fall of colonies, discoveries.
5. Hands off to live play at the "present day".

Result: every galaxy starts with real borders, grudges, ruins of fallen colonies, famous dead heroes, and wars already under way.

**[Proposed]** New-game options: seed, galaxy size (default medium), history length (e.g. 100 / 300 / 500 years), number of factions, frontier size, simulation "volatility".

### 6.2 What the simulation tracks **[Decided]**
- **Wars & borders:** declarations, campaigns, sieges, systems changing hands, peace treaties.
- **Economy & shortages:** production, trade routes, booms and busts, famines, embargoes.
- **Notable characters:** named leaders, admirals, governors, pirate lords and famous captains. They have traits, ambitions and relationships. They rise, betray, defect and die.
- **Events & disasters:** plagues, rebellions, coups, discoveries, anomalies, accidents, frontier finds.

### 6.3 Simulation levels of detail [Proposed]
To keep 100–200 systems running in real time:
- **High detail:** systems where players are. Actual ships, combat and traffic in physical space.
- **Medium detail:** nearby systems. Fleets move and trade on the map; combat results are calculated.
- **Abstract:** everywhere else. Faction-level and economy-level ticks every in-game day or week.
- An NPC fleet that enters a high-detail system becomes real ships. A real fleet that leaves becomes a data record again.

### 6.4 Time **[Decided]**
- The world clock **always runs** in real time.
- **Solo:** the player can pause.
- **Multiplayer:** **no pause** while anyone is connected. The galaxy stops only when the server is empty or shut down.
- **[Proposed]** Time scale: about 1 real minute = 1 in-game day (to tune). History-sim "ticks" are daily for the economy and weekly or monthly for politics.

---

## 7. Factions & Politics

### 7.1 Factions **[Decided: 4–6 generated major factions]**
- Generated from **templates**, for example: Imperial monarchy, Parliamentary republic, Corporate state, Theocracy, Military junta, Free colonies league, plus **pirate/outlaw** factions as minor powers.
- Each faction has: name, flag, colours, capital, government type, **ideology/values** (expansionism, militarism, trade, faith, liberty…), leader(s), territory, fleets, economy and relationships.
- Faction ship styles differ only cosmetically and in loadout preferences, since everyone shares human tech roots.

### 7.2 Reputation & politics **[Decided: reputation + living politics]**
- Each player has **reputation with every faction** and with notable characters.
- Actions affect reputation, both directly (missions, attacks, trade) and through ideology (helping slavers angers liberty factions, etc.).
- Factions declare war, make peace, form alliances, break apart in civil war, absorb each other or collapse **on their own**.
- Players can stay independent, work as contractors, or **join** a faction.

### 7.3 Rising inside a faction **[Decided]**
- Joining grants a **rank**. Rank brings a salary, access to faction ships and equipment, and responsibilities (commands, patrol duty, war calls).
- **[Proposed]** Rank ladder: Contractor → Commissioned Captain → Commodore → Admiral → Governor (granted systems) → Council/Heir → Ruler (by succession, election, coup, depending on the government type).
- Promotions come from **merit and reputation**, not stats.

### 7.4 Founding a faction **[Decided]**
- A player (or co-op group) holding stations or colonies can **declare a new faction**.
- Other factions react according to their ideologies and relationships: recognition, embargo, war.
- **[Proposed]** Requirements: own at least one colony or major station, have minimum fleet strength and funds, and declare independence (from a faction you were in, which may start a war of independence).

### 7.5 Multiplayer & factions
- Co-op only: players are always allied or neutral with each other **[Decided]**.
- **[Proposed]** Players can share a faction, run one together, or work for different factions. If two players' factions go to war, players still cannot shoot each other, but they could be on opposite sides of NPC-level conflict. *(Needs a design decision: see §16.)*

---

## 8. Ships, Fitting & Combat

### 8.1 Flight **[Decided: arcade]**
- Responsive steering. The ship slows to a stop when the player lets go of thrust. Speed and turn rate depend on hull mass and engines.
- Movement is locked to the 2D plane. Ships are 3D models, so a slight bank on turns adds feel.
- **[Proposed]** Boost/afterburner with an energy cost, plus a short dodge/strafe dash.

### 8.2 Weapons & aiming **[Decided: nose-aimed]**
- The ship turns to face where the player aims (mouse cursor or right stick). **Fixed forward guns** fire where the nose points.
- **Turrets auto-target** and fire on their own within their arcs (point-defence, secondary weapons).
- **[Proposed]** Weapon families: kinetic cannons, lasers/beams, missiles/torpedoes, mining lasers, point-defence, special (EMP, tractor). Missiles lock onto targets.

### 8.3 Defence **[Decided: shields + hull]**
- **Shields** regenerate after a delay without damage.
- **Hull** needs repair at a station, from repair modules or by repair drones.
- **[Proposed]** Simple damage modifiers (e.g. energy weapons stronger vs shields, kinetic stronger vs hull) for readable choices without a full armour layer.

### 8.4 Fitting **[Decided: slots + power/heat budget]**
- Each hull has **typed, sized slots**: weapon (S/M/L), turret, utility, engine, reactor, shield, cargo/special.
- **Power budget:** the reactor supplies power. Modules draw it either constantly or when active.
- **Heat budget:** firing, boosting and some modules generate heat. Too much heat causes overheating: weapons lock, damage, or shutdown. Heat sinks and radiators increase capacity.
- Trade-offs come from these budgets: e.g. a big-gun build that runs hot vs a sustained-fire build.

### 8.5 Hull classes [Proposed]
Shuttle / Fighter → Corvette → Frigate → Destroyer → Cruiser → Capital (Carrier, Battleship). Plus civilian lines: haulers, miners, survey ships, salvage tugs, colony ships, construction ships.
- The player can **directly fly** anything from fighters to cruisers. Capitals are flown more as command ships (slower, turrets do most of the work).

### 8.6 Fleets **[Decided: officer-led autonomy]**
- The player can own many ships. Each extra ship needs an **officer** as its captain.
- In combat, **officers' traits decide how their ships fight**. Examples: an aggressive officer charges in, a cautious one keeps range, a loyal one stays near the flagship.
- The player sets **broad stances** for the fleet: Aggressive / Escort me / Hold area / Skirmish / Retreat.
- Outside combat, ships can be sent on errands: trade runs, mining, patrols, escorting haulers. These run in the simulation while the player is elsewhere.

### 8.7 Ship destruction & death **[Decided]**
- When the flagship is destroyed, the **captain may die**. **[Proposed]** Chance of death depends on escape-pod modules, hull class and circumstances.
- If the captain survives: escape pod, rescue, and the ship and cargo are lost (insurance optional **[Proposed]**).
- If the captain dies: **the legacy continues**. The player picks a **successor**, an officer or heir, who inherits the fleet, stations, money and reputation (some reputation is lost or changed). The death is recorded in galactic history.
- **Ironman mode [Decided]:** one autosave, no reloading. The successor rule still applies. If no successor is available (no officers, no assets), the game ends.
- **Multiplayer [Proposed]:** a dead player picks a successor the same way. If they have none, they restart as a new captain in the same galaxy.

---

## 9. Crew & Officers **[Decided]**
- **Officers** are named, generated characters with **traits, skills, background, ambitions and loyalty**. They are the source of stats in this game, since the player captain has none.
- Officer roles: **Ship captain** (fleet ships), **Flagship specialist** (engineer, gunnery chief, navigator, science officer: each gives the flagship bonuses), **Station administrator**, **Envoy**.
- Officers gain experience and new traits over time, can be injured or die, and can **leave, betray or be poached** if loyalty is low. They can become notable characters in galactic history.
- **[Proposed]** Generic **crew** is a resource count per ship (minimum crew to operate, more for repairs or boarding). Crew needs pay and morale.

---

## 10. Economy

### 10.1 Production chains **[Decided]**
- Stations and colonies **produce and consume** goods. Prices come from **real stock levels** in each market.
- **[Proposed]** Starter chain (expand later):
  - Raw: ore, ice/water, gas, organics, rare minerals (frontier)
  - Tier 1: metals, fuel, food, chemicals
  - Tier 2: electronics, machinery, medicine, ship hull parts
  - Tier 3: ship modules, weapons, colony kits, luxury goods
- Shortages, wars, blockades, plagues and discoveries ripple through the chains. Players see this as price spikes, missions and opportunities.

### 10.2 Ways to earn **[Decided]**
- **Trading & hauling:** speculative trading and cargo contracts.
- **Combat & bounties:** bounty contracts, escorts, patrols, war contracts, pirate hunting.
- **Mining & salvage:** asteroid mining (mining lasers, cargo), wreck salvage (wrecks from battles, simulated or real).
- **Exploration & scanning:** survey uncharted systems, scan anomalies, find ruins, sell data to factions or the codex.

### 10.3 Money sinks [Proposed]
Ship purchases and repairs, modules, fuel, crew and officer wages, station construction and upkeep, bribes and fees, faction founding.

---

## 11. Stations & Outposts **[Decided: pick site + modules]**
- The player flies to a site in a system (orbit of a planet, asteroid field, lagrange point, frontier world), places a **station core**, then adds **modules** from a menu.
- Construction **takes time and delivered materials**. Players or their fleet must haul the materials, which creates natural hauling gameplay.
- **[Proposed]** Module types: habitat, docking, market, refinery, factory (by chain tier), shipyard, defence turrets, shield generator, sensor array, warehouse, research lab (ruin tech).
- **[Proposed]** Colonies on habitable worlds are set up by bringing a **colony ship/kit**. They grow population over time and unlock higher production.
- Stations produce income, extend sensor range and influence, and can be **attacked** by pirates or enemy factions. Holding territory makes the player a political actor.

---

## 12. Lore Presentation **[Decided: all four]**
- **Galactic Codex:** an in-game encyclopedia that fills in as the player learns about places, people, factions, events and ruins. It is built from the history log.
- **News feeds:** station broadcasts reporting wars, deaths, discoveries, shortages, and **player deeds**.
- **NPC rumours:** bar talk and dialogue about real events. Rumours can be **inaccurate or out of date**, and the further from the source the less reliable.
- **History timeline/map:** a scrubbable timeline showing borders and major events across the simulated centuries, including the player's era.

**Player legacy:** player actions (battles won, colonies founded, betrayals, discoveries) go into the same history log as NPC events. They show up in the codex, news and rumours, and NPCs can react to them.

---

## 13. Multiplayer

**Model [Decided]:** small sessions of **2–8 players**, hosted by a player (listen server) or a dedicated server. **Co-op only.**

- **Solo = a one-player local host [Decided].** It plays offline, can pause, and supports Ironman.
- **Server-authoritative simulation [Proposed]:** the host runs the galaxy simulation. Clients send inputs and receive state for the systems they are in.
- Players can be in **different systems at once**. The simulation runs high detail in every system that contains a player.
- **[Proposed]** Joining later: a player who joins an existing galaxy starts as a new captain (or rejoins their saved captain) in the current world state.
- **[Proposed]** Shared or private assets: each player owns their own ships and stations by default, with options to share fleets, cargo, money and factions.
- **Ironman in multiplayer:** see §16.

---

## 14. Controls [Proposed]

| Action | Mouse + Keyboard | Gamepad |
|---|---|---|
| Thrust / strafe | W A S D | Left stick |
| Aim (ship faces) | Mouse cursor | Right stick |
| Fire primary / secondary | LMB / RMB | RT / LT |
| Boost | Shift | L3 or LB |
| Dash | Space | A |
| Target nearest / cycle | T / Tab | RB / D-pad |
| Fleet stance menu | F (radial) | Hold Y (radial) |
| Cruise mode | C | X |
| Interact / dock | E | B (context) |
| Galaxy map / system map | M / N | View button |
| Pause (solo) | Esc | Start |

---

## 15. MVP Scope **[Decided: fly, fight, trade in a few systems]**

Goal: prove the core feel and loop is fun before building the deep simulation.

**In scope**
- 3–6 hand-placed or simply generated systems connected by hyperlanes
- Arcade flight with nose-aimed guns and auto-turrets, mouse + keyboard and gamepad
- Shields + hull, destruction, simple respawn (death and legacy come later)
- 2–3 player hulls, a small module set using slots + power/heat
- Docking at stations: market (buy/sell), shipyard/outfitter, repair
- A simple economy: 5–8 goods, stocks and prices per station, slow production/consumption ticks
- Basic NPC traffic: traders, pirates and patrols with simple AI
- Basic jobs: bounty, delivery
- Save/load (solo)
- Low-poly placeholder art, a basic HUD

**Out of scope for MVP** (planned for later milestones): history simulation, world-gen at scale, factions and reputation, officers and fleets, stations building, mining/exploration depth, codex/news, multiplayer.

**Architecture work in the MVP [Proposed]:** even though multiplayer comes later, build the MVP with a **simulation/presentation split** and **server-authoritative-friendly** structure. Retrofitting networking into a single-player-only design is very expensive.

### Proposed milestone roadmap
1. **M1 – MVP:** fly, fight, trade (above).
2. **M2 – Living sector:** factions, reputation, economy production chains, NPC fleets with medium/abstract detail levels.
3. **M3 – Build up:** officers, fleets with officer-led AI, station building, mining and salvage.
4. **M4 – History:** world-gen with a centuries-long pre-simulation, notable characters, events, codex, news, rumours, timeline.
5. **M5 – Frontier:** exploration, scanning, ruins, anomalies, colonisation race, rare resources.
6. **M6 – Power:** faction ranks, founding a faction, death/legacy/successors, Ironman.
7. **M7 – Multiplayer:** co-op sessions, sync, join/leave, shared assets.

*(The milestone order may need to change if multiplayer needs to be playable early. See §16.)*

---

## 16. Open Questions (for the next design pass)

**Multiplayer**
1. In multiplayer, what does Ironman mean? Server-wide setting, per player, or solo only?
2. Can co-op players join **opposing factions** that are at war? What happens to their shared assets or alliance then?
3. Should multiplayer arrive **earlier** in the roadmap? This affects how much networking the MVP needs.
4. Do player captains persist on a server between sessions, and what happens to an offline player's fleet and stations while the clock keeps running?

**Gameplay**
5. How does the player **start**? Choose a starting background (e.g. ex-navy, trader, frontier surveyor, smuggler) that sets ship, money and reputation?
6. Boarding and capturing ships: yes or no?
7. Can players **invade/capture** stations and colonies, or only build their own?
8. Smuggling and contraband / law enforcement: in scope?
9. Should there be an optional **authored main mystery** later (e.g. what ended the ancient human expansion), even though the game is a sandbox?

**World & lore**
10. What is the backstory premise? (E.g. how humanity left Earth, whether Earth still exists or is lost, what the earlier "lost expansion" was.)
11. What FTL tech explains the hyperlanes, and why do new lanes open at the frontier?
12. Naming conventions and cultural flavours for the generated factions.

**Presentation**
13. Camera: fixed top-down, angled ¾ view, or zoomable between both?
14. Music and audio direction.
15. UI style (diegetic holograms vs clean flat UI).

---

## 17. Glossary
- **System:** a star system; a free-flight play space.
- **Hyperlane:** a connection between systems used for jumping.
- **Frontier:** uncharted or unclaimed systems at the edge of human space.
- **History log:** the record of every simulated event, which drives the codex, news and rumours.
- **Officer:** a named character who captains a ship or fills a specialist role.
- **Legacy:** passing the player's assets to a successor when the captain dies.
