// The engine multiplies the mouse's way by Module.devicePixelRatio, which our page changes with the size of the window
// (Assets/WebGLTemplates/ZombieGrandZ). This takes it back to the screen's own ratio, as on Unity's page.
mergeInto(LibraryManager.library, {
  ZgzMouseScale: function () {
    var screen = window.devicePixelRatio || 1;
    return screen / (Module.devicePixelRatio || screen);
  }
});
