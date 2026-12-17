// While an admin plays, F10 is for the game and not for the menu of the browser (Game.Admin.UI.BrowserKey).
mergeInto(LibraryManager.library, {
  ZgzKeepF10: function (keep) {
    if (!window.zgzKeepF10) {
      window.zgzKeepF10 = function (e) {
        if (e.code === 'F10') {
          e.preventDefault();
        }
      };
    }

    window.removeEventListener('keydown', window.zgzKeepF10, true);
    if (keep) {
      window.addEventListener('keydown', window.zgzKeepF10, true);
    }
  }
});
