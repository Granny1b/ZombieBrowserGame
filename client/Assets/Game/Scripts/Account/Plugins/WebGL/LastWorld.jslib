// ADR 035: the character that played last in this browser and its game server, as one text.
mergeInto(LibraryManager.library, {
  ZgzWorldRead: function () {
    var text = '';
    try { text = window.localStorage.getItem('zgz.world') || ''; } catch (e) { }
    var size = lengthBytesUTF8(text) + 1;
    var buffer = _malloc(size);
    stringToUTF8(text, buffer, size);
    return buffer;
  },

  ZgzWorldWrite: function (text) {
    try { window.localStorage.setItem('zgz.world', UTF8ToString(text)); } catch (e) { }
  }
});
