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

Did you not like it? **Ctrl+Z** takes the whole weapon away again. That works until it is in git or in a server build. After that a player may own one, so you can only take it out of the loot.

**Find a weapon:** type in *Search* (name, type or ammo), or change *Sorted*.

**Compare:** the page **Compare** puts up to three weapons side by side. Choose under *Where the shots hit* if the other player wears a vest. The best number in a line is bold.

**Ammo:** page **Handling > Kinds of ammo...** changes what ammo does and makes new ammo. Then choose it for the weapon on the same page, and put it in a loot list, or nobody can find it.

## Change or make other items

**Tools > Item Editor**. Click an item and change its numbers. For a new one, click an item of the same kind first, then type a name under **Make a new one**. A new vest, helmet or backpack works, but it cannot be seen on the body yet: that needs a fitted model.

## When do players see it?

Not at once. They get it with the next build:

- another model: a new **web page**;
- a weapon, ammo or item: a new **server and web page**, put online together.

## Good to know

- A shot at the head kills a player at once, **also through a helmet**. That is a rule of the game now (*headshots kill*). Vests do work.
- "Heavy for the browser" is a warning, not a ban. One heavy chest is fine. A heavy zombie is there forty times.
- "The page loads longer" means: this model brings a large picture that nothing else in the game uses. Models from a pack the game already uses do not have that.
- The first time you open the zombies, Unity looks through all packs for them. That takes about half a minute, later it is quick.
