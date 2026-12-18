// A browser may refuse the mouse, for a second or so after Escape for example. The game sees that and asks again at the next
// click. Nobody catches the refusal in Unity's code, though, and then its loader shows the player an error box.
(function () {
  var ask = typeof Element !== 'undefined' && Element.prototype.requestPointerLock;
  if (!ask || ask.refusalCaught) return;
  function catching() {
    var answer = ask.apply(this, arguments);
    if (answer && answer.catch) {
      answer.catch(function (why) { console.log('[Mouse] the browser kept it: ' + (why && why.name)); });
    }
    return answer;
  }
  catching.refusalCaught = true;
  Element.prototype.requestPointerLock = catching;
})();
