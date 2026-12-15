using System.Runtime.CompilerServices;

// Game.Net.Server holds server-authority code (hitbox history, hit validation). Its asmdef define constraint
// "UNITY_SERVER || UNITY_EDITOR" compiles it into the Linux dedicated server build and the editor (for EditMode
// tests), never into WebGL or Windows client builds. It references Game.Net only: no netcode library types.
[assembly: InternalsVisibleTo("Game.Tests.EditMode")]
[assembly: InternalsVisibleTo("Game.Tests.Zombies")]
