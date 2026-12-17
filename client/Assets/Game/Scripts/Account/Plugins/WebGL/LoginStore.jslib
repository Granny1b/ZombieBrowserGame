// ADR 011 S8: the refresh token is all that stays in the browser. Storage can be switched off or full: then the player
// logs in again next time.
mergeInto(LibraryManager.library, {
  ZgzLoginRead: function () {
    var text = '';
    try { text = window.localStorage.getItem('zgz.login') || ''; } catch (e) { }
    var size = lengthBytesUTF8(text) + 1;
    var buffer = _malloc(size);
    stringToUTF8(text, buffer, size);
    return buffer;
  },

  ZgzLoginWrite: function (text) {
    try {
      var value = UTF8ToString(text);
      if (value) {
        window.localStorage.setItem('zgz.login', value);
      } else {
        window.localStorage.removeItem('zgz.login');
      }
    } catch (e) { }
  },

  ZgzReload: function () {
    window.location.reload();
  }
});
