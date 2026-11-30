# Trophies via Bag Randomizer

<tl;dr> overhaul the logic that awards trophies to avoid draughts & deluges


## The Problem
On death, enemies have a chance to drop a special item special to their type, a trophy. These are sometimes used in crafting recipes, from trinkets to armors to rugs ~~to storage chests~~ (fixed in v1.0.31). While skeletons and greydwarves are so plentiful their trophies come at a steady-enough rate, more rare enemies present undesired behavior as they're not encountered frequently enough; without enough flux behind them, the encounters are not approaching their statistical behavior.

This is a problem of the approach taken by the developer, as a probability scoped to the local event remains at the whim of the random number generator. The most infamous example, the Bear Trophy, has a fair number of Support pages with titles like _"Bears won't give me head"_. The Bear Trophy has a [drop rate of 10%](https://valheim.weirdgloop.org/w/Trophies#Black_Forest). The probability of getting no head after dealing with 50 bears, $0.9^{50}=5.15 e^{-3}$; with a game that has tens of thousands of users, this unfortunate outcome would be expected for a handful of them.


## The Solution

Instead of guessing every time, we now draw from a bag. The bag holds number of tries, of which one is a winner that awards a trophy, while the rest do not. This approach is inspired by the bag randomizer used in games like Tetris.

Upon initialization, the mod reads the game's database to learn all the `GameObjects` with a `Character` script, that have `DropItems`, for which one is of type `Trophy`. Using the drop's probability, it defines a bag size, such that $1/p=s$, with special logic to approximate the true probability when this doesn't map onto integers (i.e. the bag size).

It randomly determines one of these tries to be the winner (or reads it from a save-game), and as enemies are defeated, a counter is increased, until we've drawn-out the bag. Once empty of tries, a new bag is generated, with a new random winner in it. Kill 10 bears and you are _guaranteed_ to get a head; more often if these are starred.

For starred enemies, [each star doubles the likelihood of a drop](https://valheim.weirdgloop.org/w/Skeleton#Drops). For this code, each star doubles the number of draws from the bag: if a 0-star skeleton advances it by 1, then a 1-star skeleton by 2, a 2-star by 4, and so on. Special handling is done when overflowing a bag, generating the next bag with progress already done in it and a trophy in future tries; this maintains the expected probability true, while still rewarding the player for their progress.

Bag progress is persisted into the character's save-game. As the tries are only advanced by defeating enemies, reloading & rekilling the enemy does not change the outcome; however the trophy is guaranteed in a fixed number of tries. In other words "save scumming" is not possible, but neither is it necessary.

> [!NOTE]
> As of Valheim v1.0.31, the game uses `System.Net.Http` v4.2 & `System.IO.Compression` v4.2, neither of which is available anymore. Currently, I get compiler warnings about building against v4.1 locally. This *should* be fine as the game's runtime will be 4.2, so building against an earlier API should remain compatible on a newer runtime, provided it compiles. Which it does. Regardless, to supress the warning in the `.csproj` file: `<NoWarn>MSB3277</NoWarn>`


### Ideas & ToDo

 - [x] Bag creation at ZNetScene.Awake: tune logic so the update doesn't create new bags of everything, but just updates values
 - [x] refactor: BjornSleeping and Bjron should both count towards the same trophy bag; track by trophy itself, not enemy type
 - [ ] Bag creation at Player.Load: tune logic so the load doesn't create unnecessary bags, just updates values?
 - [x] Add a configuration setting for logging verbosity
 - [ ] Configuration / console command to purge & reset bags
 - [ ] Console commands to print-out bags?
 - [ ] "immersive" in-game progress reports?
