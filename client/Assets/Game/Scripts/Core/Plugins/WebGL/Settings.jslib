// ADR 035: the player's settings stay in this browser, as one text. Storage can be switched off or full: then they last for
// this visit only.
mergeInto(LibraryManager.library, {
  ZgzSettingsRead: function () {
    var text = '';
    try { text = window.localStorage.getItem('zgz.settings') || ''; } catch (e) { }
    var size = lengthBytesUTF8(text) + 1;
    var buffer = _malloc(size);
    stringToUTF8(text, buffer, size);
    return buffer;
  },

  ZgzSettingsWrite: function (text) {
    try { window.localStorage.setItem('zgz.settings', UTF8ToString(text)); } catch (e) { }
  }
});
