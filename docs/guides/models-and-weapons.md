# Models, weapons and items: a short guide

For the owner of the game. No programming needed. Three windows in Unity's menu **Tools**:

| Window | For |
|---|---|
| **Model Manager** | which model the game uses for a zombie, the player, a weapon, a chest, a picture in the backpack |
| **Weapon Creator** | new weapons, their numbers, hands, sounds and where players find them |
| **Item Editor** | medicine, food, drinks, vests, helmets, backpacks |

**Ctrl+Z** takes back what you did. Nothing is deleted without a question. Stop the game before you change something.

Pictures of the windows show bought art, so they are not on GitHub. They are on your computer in `client/AnimationReview/guide/`. They are numbered: 1 Model Manager, 2 a new weapon, 3 what is still missing, 4 compare, 5 ammo, 6 Item Editor.

## Switch a model

1. **Tools > Model Manager**. Click a thing on the left, for example *Infected* under Zombies. A red **!** in the list means that something is not good there.
2. The card **Now in the game** shows what is used. Look at the red lines: they say when a model is missing, too heavy for the browser, or makes the page load longer.
3. Click a picture in the grid below. It appears beside the old one as **New**. Drag to turn it. The search takes parts of a name: `rifle 02`.
4. **Use this**. Done. **Back to the game's own** takes it back.
5. **Add to favourites** keeps a model in a short list; from there one click is enough.

Grey pictures do not fit. Hold the mouse over one, or click it, to read why. A model that is too large, turned or in the wrong place is put right under **Size and place**.

Your choice stays, also after *Apply All Local Looks*. It is kept on this computer, in this copy of the project. So build the web page from the same copy.

## Make a weapon

1. **Tools > Weapon Creator > New weapon...**
2. Click the **kind**, then the **numbers** to begin with (or a copy of one of your own weapons).
3. **Choose a model...**, or leave it for later.
4. Type the **name** and press **Make the weapon**. With "Put the hands on it right away" this takes a while; a bar shows how far it is.
5. The first page now shows **What is still missing**: hands, sounds, where players find it. The button behind a line brings you there.
6. **Try it** starts the game with the weapon in your hands. That can take a minute.
7. **Firing range** does the same, in front of targets at 5, 10, 25, 50, 80 and 150 metres.

Did you not like it? **Ctrl+Z** takes the whole weapon away again. That works until it is in git or in a server build. After that a player may own one, so you can only take it out of the loot.

**Find a weapon:** type in *Search* (name, type or ammo), or change *Sorted*.

**Compare:** the page **Compare** puts up to three weapons side by side. Choose under *Where the shots hit* if the other player wears a vest. The best number in a line is bold.

**Ammo:** page **Handling > Kinds of ammo...** changes what ammo does and makes new ammo. Then choose it for the weapon on the same page, and put it in a loot list, or nobody can find it.

**How it feels:** page **Handling > How it feels** changes how a weapon kicks in the hands, how the camera stands while you aim, how it is held before a wall and whether the empty magazine falls. It does not change where a shot goes or how much it hurts. **Back to the first numbers** takes it all back. A weapon that shows another weapon's model also feels like that one: change it there, or give yours a model of its own.

## Measure a weapon on the firing range

Press **Firing range** in the Weapon Creator. Walk to the orange line and shoot. The rounds never run out. The panel on the left shows:

- how many shots hit, and where: head, body or legs;
- the damage, and the damage per second;
- the last kill: how many shots and seconds it took, beside what it should take **on paper**. Paper means every shot in the body. Headshots make you faster than paper, misses slower;
- **how the shots climbed**: grey is what the weapon does by itself, amber is what you did. Pull the mouse down and the amber dots stay low.

**J** changes the armour on the targets: none, light vest, heavy. Heavy is only for testing, there is no such vest in the game yet. **K** starts the numbers over.

There is no internet delay on the range, so real fights are a little harder. The range is only in Unity; players never see it.

## Change or make other items

**Tools > Item Editor**. Click an item and change its numbers. For a new one, click an item of the same kind first, then type a name under **Make a new one**. A new vest, helmet or backpack works, but it cannot be seen on the body yet: that needs a fitted model.

## When do players see it?

Not at once.

- **Only numbers of weapons, ammo or the rules** (damage, range, recoil, magazine): publish them, see below. No build is needed.
- Another model: a new **web page**.
- A new weapon, ammo or item, a name, weapon parts, or numbers of other items: a new **server and web page**, put online together.

## Publish weapon numbers

1. **Tools > Publish Weapon Numbers**, or **Publish...** in the Weapon Creator.
2. Open the tunnel to the game's computer (`infra/README.md`). The address is then `http://localhost:8001`.
3. Type the password once and press **Remember it**. It is `CONTENT_ADMIN_TOKEN` in `infra/.env` on the game's computer. It stays on this computer.
4. **Compare** shows what is different. Nothing is sent yet.
5. Write what you changed and press **Publish these numbers**. You get a version number.
6. On the game's computer, put that number into `GAMESERVER_CONTENT_VERSION` in `infra/.env` and start the game server again: `docker compose up -d gameserver-1`. Players come back by themselves and have the new numbers; they do not have to load the page again.

**Go back:** put the older number there and start the server again. `0` means the numbers of the build.

**Work with an older version:** *Older versions > What is different? > Put the numbers of version ... into my weapons*. Ctrl+Z takes that back.

After a build with a **new weapon**, publish once. Older versions do not know that weapon, so the new server refuses them and plays with the numbers of its build.

## Look at the parts of a weapon

The page **Attachments** in the Weapon Creator shows the weapon with its places. Tick *Parts can go here* to allow parts in a place, and choose a part to see how it sits. What a part does is in **Tools > Item Editor** under *Weapon parts*.

## Good to know

- A shot at the head kills a player at once, **also through a helmet**. That is a rule of the game now (*headshots kill*). Vests do work.
- "Heavy for the browser" is a warning, not a ban. One heavy chest is fine. A heavy zombie is there forty times.
- "The page loads longer" means: this model brings a large picture that nothing else in the game uses. Models from a pack the game already uses do not have that.
- The first time you open the zombies, Unity looks through all packs for them. That takes about half a minute, later it is quick.
