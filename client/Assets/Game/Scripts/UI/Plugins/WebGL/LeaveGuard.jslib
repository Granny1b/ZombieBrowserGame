// ADR 005 W25: while the player is in a match, ask before the browser tab closes or navigates away (Ctrl+W, Ctrl+T
// then closing, back/forward). Armed and disarmed from C# (Game.UI.LeaveGuard); the browser shows its own generic prompt.
mergeInto(LibraryManager.library, {
  ZgzSetLeaveGuard: function (armed) {
    if (!window.zgzLeaveGuard) {
      window.zgzLeaveGuard = function (e) {
        e.preventDefault();
        e.returnValue = '';
        return '';
      };
    }

    window.removeEventListener('beforeunload', window.zgzLeaveGuard);
    if (armed) {
      window.addEventListener('beforeunload', window.zgzLeaveGuard);
    }
  }
});
