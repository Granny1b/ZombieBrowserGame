using System;
using System.Collections.Generic;
using Game.Contracts.Accounts;
using Game.Contracts.Social;
using Game.UI;
using UnityEngine;
using UnityEngine.UI;
using static Game.UI.HudBuilder;
using static Game.UI.UiKit;

namespace Game.Social.UI
{
    /// <summary>
    /// The two panels with the friends and the party (ADR 019 G2, G9): in the menu beside the characters, and in the game on P,
    /// there without Ready and Start. They show what <see cref="SocialClient"/> knows. The lists are built again only when
    /// something in them has changed; the typed name, the focus and the place in a list stay.
    /// </summary>
    internal sealed class SocialPanels
    {
        public const float Width = 430f;
        public const float Height = 640f;

        private const string LeaveRow = "leave";
        private const float ListWidth = Width - 20f;
        private const float RowHeight = 56f;
        private static readonly Color RowColour = new Color(1f, 1f, 1f, 0.05f);
        private static readonly Color Green = new Color(0.5f, 0.85f, 0.5f, 1f);

        private readonly SocialClient _client;
        private readonly IMenuDoor _door;
        private readonly Font _font;
        private readonly CanvasGroup _friendsLook, _partyLook;
        private readonly UiTextField _name;
        private readonly Text _friendsSay, _partyTitle, _partySay;
        private readonly RectTransform _friends, _party, _buttons;

        private string _account; // whose panels these are
        private int _version = -1;
        private bool _changed;
        private bool _wasFree, _hadCharacter, _wasPlaying;
        private string _more = string.Empty; // the row whose other buttons are open
        private string _question; // asked once more before it is done
        private Action _yes;
        private bool _byParty; // which panel the last click was in: there stands why it did not work
        private string _notAllowed = string.Empty;
        private string _own = string.Empty; // what is wrong with the typed name
        private string _asked = string.Empty; // who was asked to be a friend
        private float _y;

        private struct Knob
        {
            public string Text;
            public float Width;
            public Color Colour;
            public Action Act;

            public Knob(string text, float width, Color colour, Action act) => (Text, Width, Colour, Act) = (text, width, colour, act);
        }

        private struct Choice
        {
            public string Text;

            /// <summary>Asked first; null = it is done at once.</summary>
            public string Question;

            public Action Act;

            public Choice(string text, string question, Action act) => (Text, Question, Act) = (text, question, act);
        }

        /// <param name="door">Null in the game.</param>
        public SocialPanels(SocialClient client, RectTransform place, Font font, IMenuDoor door, float friendsX, float partyX, float y)
        {
            (_client, _door, _font) = (client, door, font);
            var friends = Box("Friends", place, friendsX, y, out _friendsLook);
            Words("FRIENDS", friends, 288f, 40f, 24, Color.white);
            _name = Field("FriendName", friends, "Name of a character", string.Empty, AccountRules.NameMaxLength, font);
            Place((RectTransform)_name.transform, -50f, 232f, 300f, 52f);
            _name.Submitted += _ => Ask(_name.text.Trim());
            Push("Add", friends, 160f, 232f, 90f, Plain, () => Ask(_name.text.Trim()));
            _friendsSay = Words(string.Empty, friends, 180f, 46f, 18, Amber);
            _friends = Scroll("FriendList", friends, -82f, 460f);

            var party = Box("Party", place, partyX, y, out _partyLook);
            _partyTitle = Words(string.Empty, party, 288f, 40f, 24, Color.white);
            _party = Scroll("PartyList", party, 78f, 370f);
            _partySay = Words(string.Empty, party, -145f, 72f, 18, Quiet);
            _buttons = Rect("Buttons", party, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            Update();
        }

        /// <summary>Every frame while they are shown.</summary>
        public void Update()
        {
            if (_account != _client.AccountId)
            {
                (_account, _own, _asked, _more, _question, _yes) = (_client.AccountId, string.Empty, string.Empty, string.Empty, null, null);
                (_name.text, _changed) = (string.Empty, true);
            }

            var free = _door != null && _door.IsFree;
            var hasCharacter = _door != null && _door.HasCharacter;
            var playing = _client.IsPartyPlaying;
            if (_version == _client.Version && !_changed && free == _wasFree && hasCharacter == _hadCharacter && playing == _wasPlaying)
            {
                return;
            }

            (_version, _changed, _wasFree, _hadCharacter, _wasPlaying) = (_client.Version, false, free, hasCharacter, playing);
            _friendsLook.gameObject.SetActive(_client.State != SocialState.Off);
            _partyLook.gameObject.SetActive(_client.State != SocialState.Off);
            _friendsLook.alpha = _partyLook.alpha = _client.IsStale ? 0.55f : 1f;
            Empty(_friends);
            Empty(_party);
            Empty(_buttons);
            var isOn = _client.State == SocialState.On;
            _name.interactable = isOn;
            _partyTitle.text = !isOn || !_client.IsInParty ? "YOUR PARTY"
                : $"YOUR PARTY  {_client.Now.party.members.Length} / {_client.Now.party.maxMembers}";
            _friendsSay.text = !isOn ? SocialWords.OtherAccount : _byParty ? string.Empty : Said();
            _partySay.text = string.Empty;
            if (isOn)
            {
                DrawFriends(_client.Now);
                DrawParty(_client.Now);
                DrawStart(_client.Now.party);
            }
        }

        /// <summary>What came of the last click.</summary>
        private string Said()
        {
            if (_client.Problem.Length > 0)
            {
                return SocialWords.Problem(_client.Problem, _notAllowed);
            }

            if (_own.Length > 0 || _asked.Length == 0 || _client.IsBusy)
            {
                return _own;
            }

            return Array.Exists(_client.Now.friends, f => string.Equals(f.characterName, _asked, StringComparison.OrdinalIgnoreCase))
                ? $"{_asked} is your friend now." : $"You have asked {_asked}.";
        }

        // ------------------------------------------------------------------ the lists

        private void DrawFriends(SocialResponse now)
        {
            _y = 0f;
            Head(now.requests.Length > 0, "Want to be your friend");
            foreach (var request in now.requests)
            {
                var (id, name, row) = (request.accountId, SocialWords.Name(request.characterName), "r" + request.accountId);
                Row(_friends, name, string.Empty, Quiet,
                    new Knob("Yes", 70f, Main, () => Do(false, () => _client.AnswerFriend(id, true), "One of you has too many friends.")),
                    new Knob("No", 60f, Plain, () => Do(false, () => _client.AnswerFriend(id, false))),
                    Dots(row));
                More(_friends, row, false, new Choice("Block", $"Block {name}?", () => _client.Block(id)));
            }

            Head(now.friends.Length > 0 && now.requests.Length > 0, "Friends");
            var canInvite = !_client.IsInParty || _client.IsLeader && now.party.members.Length < now.party.maxMembers;
            foreach (var friend in now.friends)
            {
                var (id, name, row) = (friend.accountId, SocialWords.Name(friend.characterName), "f" + friend.accountId);
                var isMember = Array.Exists(now.party.members, m => m.accountId == id);
                var about = SocialWords.Where(friend.online, friend.inWorld);
                Action invite = null;
                if (canInvite && !isMember)
                {
                    invite = () => Do(true, () => _client.Invite(id), "You can only invite friends.");
                }

                Row(_friends, name, isMember ? about + ", in your party" : _client.WasInvited(id) ? about + ", invited" : about,
                    friend.online || friend.inWorld ? Green : Quiet, new Knob("Invite", 90f, Plain, invite), Dots(row));
                More(_friends, row, false,
                    new Choice("End friendship", $"End the friendship with {name}?", () => _client.RemoveFriend(id)),
                    new Choice("Block", $"Block {name}?", () => _client.Block(id)));
            }

            if (now.friends.Length == 0 && now.requests.Length == 0)
            {
                Note(_friends, "No friends yet. Type the name of a friend's character and press Add.", 60f);
            }

            Head(now.sent.Length > 0, "Asked, no answer yet");
            foreach (var sent in now.sent)
            {
                var id = sent.accountId;
                Row(_friends, SocialWords.Name(sent.characterName), string.Empty, Quiet,
                    new Knob("Take back", 120f, Plain, () => Do(false, () => _client.RemoveFriend(id))));
            }

            Head(now.blocked.Length > 0, "Blocked");
            foreach (var blocked in now.blocked)
            {
                var id = blocked.accountId;
                Row(_friends, SocialWords.Name(blocked.characterName), string.Empty, Quiet,
                    new Knob("Unblock", 110f, Plain, () => Do(false, () => _client.Unblock(id))));
            }

            End(_friends);
        }

        private void DrawParty(SocialResponse now)
        {
            _y = 0f;
            foreach (var invite in now.invites)
            {
                var id = invite.partyId;
                Row(_party, SocialWords.Name(invite.fromName), _client.IsInParty ? "invites you: you leave your party" : "invites you", Amber,
                    new Knob("Join", 74f, Main, () => Do(true, () => _client.AnswerInvite(id, true), "That invitation is over.")),
                    new Knob("No", 60f, Plain, () => Do(true, () => _client.AnswerInvite(id, false))));
            }

            if (!_client.IsInParty)
            {
                Note(_party, SocialWords.NoParty, 130f);
            }

            var party = now.party;
            foreach (var member in party.members)
            {
                var (id, characterName, name, row) =
                    (member.accountId, member.characterName, SocialWords.Name(member.characterName), "m" + member.accountId);
                var isMe = id == _client.AccountId;
                var isLeader = id == party.leaderAccountId;
                var about = _door == null || isLeader && !member.ready
                    ? SocialWords.Where(member.online, member.inWorld) : SocialWords.Member(member);
                Row(_party, isMe ? name + " (you)" : name, isLeader ? about + ", leader" : about,
                    SocialWords.HoldsUp(party, member) && _door != null ? Amber : member.online || member.inWorld ? Green : Quiet,
                    isMe ? default : Dots(row));
                if (isMe)
                {
                    continue;
                }

                var choices = new List<Choice>();
                if (_client.IsLeader)
                {
                    choices.Add(new Choice("Make leader", $"Make {name} the leader?", () => _client.MakeLeader(id)));
                    choices.Add(new Choice("Put out", $"Put {name} out of the party?", () => _client.Kick(id)));
                }

                if (!IsKnown(now, id))
                {
                    choices.Add(new Choice("Ask as friend", null, () => Ask(characterName)));
                }

                choices.Add(new Choice("Block", $"Block {name}?", () => _client.Block(id)));
                More(_party, row, true, choices.ToArray());
            }

            End(_party);
        }

        private static bool IsKnown(SocialResponse now, string id) => Array.Exists(now.friends, f => f.accountId == id) ||
            Array.Exists(now.sent, f => f.accountId == id) || Array.Exists(now.requests, f => f.accountId == id);

        private void DrawStart(PartyDto party)
        {
            var said = _byParty ? Said() : string.Empty;
            _partySay.color = said.Length > 0 || _client.IsCalled ? Amber : Quiet;
            _partySay.text = said.Length > 0 ? said : _client.IsCalled ? SocialWords.Called
                : _client.IsStale ? "No answer. Trying again..."
                : !_client.IsInParty || _door == null ? string.Empty
                : !_door.HasCharacter ? SocialWords.NeedsCharacter
                : _client.IsPartyPlaying ? SocialWords.Playing : SocialWords.Start(party, _client.AccountId);
            if (!_client.IsInParty)
            {
                return;
            }

            var me = _client.Me;
            if (_door != null && me != null)
            {
                var canGo = _door.HasCharacter && !_client.IsBusy && !_client.IsCalled;
                if (_client.IsPartyPlaying)
                {
                    Push("Go with them", _buttons, 0f, -212f, 390f, Main, () =>
                    {
                        _client.GoToParty();
                        _door.GoIn(false);
                    }, canGo && _door.IsFree);
                }
                else if (_client.IsLeader)
                {
                    Push("Start together", _buttons, 0f, -212f, 390f, Main, () => Do(true, _client.Start),
                        canGo && !Array.Exists(party.members, m => SocialWords.HoldsUp(party, m)));
                }
                else
                {
                    var ready = !me.ready;
                    Push(ready ? "Ready" : "Not ready", _buttons, 0f, -212f, 390f, ready ? Main : Plain,
                        () => Do(true, () => _client.SetReady(ready)), canGo);
                }
            }

            if (_more == LeaveRow)
            {
                Push("Yes, leave", _buttons, -100f, -276f, 190f, Main, () => Do(true, _client.LeaveParty));
                Push("Stay", _buttons, 100f, -276f, 190f, Plain, () => Open(LeaveRow));
            }
            else
            {
                Push("Leave the party", _buttons, 0f, -276f, 390f, Plain, () => Open(LeaveRow));
            }
        }

        // ------------------------------------------------------------------ what the buttons do

        private void Ask(string name) => Do(false, () =>
        {
            _own = MenuText.NameProblem(name);
            if (_own.Length == 0)
            {
                _client.AskFriend(name, () =>
                {
                    _asked = name;
                    _name.text = string.Empty;
                });
            }
        }, "That is you, or your list is full.");

        private void Do(bool byParty, Action act, string notAllowed = "That is not possible any more.")
        {
            if (_client.IsBusy)
            {
                return;
            }

            (_byParty, _notAllowed, _own, _asked) = (byParty, notAllowed, string.Empty, string.Empty);
            (_more, _question, _yes, _changed) = (string.Empty, null, null, true);
            _client.Forget();
            act();
        }

        private void Open(string row)
        {
            _more = _more == row ? string.Empty : row;
            (_question, _yes, _changed) = (null, null, true);
        }

        /// <summary>The buttons of a row that are not shown at first; what cannot be taken back asks once more.</summary>
        private void More(RectTransform list, string row, bool byParty, params Choice[] choices)
        {
            if (_more != row)
            {
                return;
            }

            if (_question != null)
            {
                Note(list, _question, 30f);
                Small("Yes", list, 4f, _y - 2f, 197f, Main, () => _yes());
                Small("No", list, 209f, _y - 2f, 197f, Plain, () => Open(row));
                _y -= 50f;
                return;
            }

            for (var i = 0; i < choices.Length; i++)
            {
                var choice = choices[i];
                Small(choice.Text, list, i % 2 == 0 ? 4f : 209f, _y - 2f, 197f, Plain, () =>
                {
                    if (choice.Question == null)
                    {
                        choice.Act();
                        return;
                    }

                    _question = choice.Question;
                    _yes = () => Do(byParty, choice.Act);
                    _changed = true;
                });
                _y -= i % 2 == 1 || i == choices.Length - 1 ? 50f : 0f;
            }
        }

        // ------------------------------------------------------------------ parts

        private static RectTransform Box(string name, RectTransform place, float x, float y, out CanvasGroup look)
        {
            var box = Img(name, place, Panel);
            box.raycastTarget = true; // the wheel and clicks end here
            Place(box.rectTransform, x, y, Width, Height);
            look = box.gameObject.AddComponent<CanvasGroup>();
            return box.rectTransform;
        }

        private Text Words(string text, Transform parent, float y, float height, int size, Color colour)
        {
            var label = Label("Text", parent, size, TextAnchor.MiddleLeft, colour, _font);
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            Place(label.rectTransform, 0f, y, 390f, height);
            label.text = text;
            return label;
        }

        private void Push(string text, Transform parent, float x, float y, float width, Color colour, Action action, bool enabled = true) =>
            Place((RectTransform)UiKit.Button(text, parent, colour, _font, action, enabled).transform, x, y, width, 52f);

        /// <summary>In a list, from its top left corner.</summary>
        private void Small(string text, RectTransform list, float left, float top, float width, Color colour, Action action)
        {
            var rect = (RectTransform)UiKit.Button(text, list, colour, _font, action).transform;
            FromTopLeft(rect, left, top, width, 42f);
            rect.GetComponentInChildren<Text>().fontSize = 19;
        }

        private Text Left(RectTransform list, string text, float left, float top, float width, float height, int size, Color colour)
        {
            var label = Label("Text", list, size, TextAnchor.MiddleLeft, colour, _font);
            FromTopLeft(label.rectTransform, left, top, width, height);
            label.text = text;
            return label;
        }

        private static void FromTopLeft(RectTransform rect, float left, float top, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            Place(rect, left, top, width, height);
        }

        private Knob Dots(string row) => new Knob("...", 46f, _more == row ? Raised : Plain, () => Open(row));

        private void Head(bool isShown, string text)
        {
            if (isShown)
            {
                Left(_friends, text, 8f, _y - 2f, ListWidth - 16f, 30f, 17, Quiet);
                _y -= 34f;
            }
        }

        private void Note(RectTransform list, string text, float height)
        {
            Left(list, text, 8f, _y - 4f, ListWidth - 16f, height, 18, Quiet).horizontalOverflow = HorizontalWrapMode.Wrap;
            _y -= height + 8f;
        }

        private void Row(RectTransform list, string name, string about, Color colour, params Knob[] knobs)
        {
            FromTopLeft(Img("Row", list, RowColour).rectTransform, 0f, _y, ListWidth, RowHeight);
            var right = ListWidth - 6f;
            for (var i = knobs.Length - 1; i >= 0; i--)
            {
                if (knobs[i].Act != null)
                {
                    right -= knobs[i].Width;
                    Small(knobs[i].Text, list, right, _y - 7f, knobs[i].Width, knobs[i].Colour, knobs[i].Act);
                    right -= 6f;
                }
            }

            var hasAbout = about.Length > 0;
            Left(list, name, 10f, _y - (hasAbout ? 4f : 14f), right - 10f, 28f, 20, Color.white);
            if (hasAbout)
            {
                Left(list, about, 10f, _y - 30f, right - 10f, 22f, 16, colour);
            }

            _y -= RowHeight + 6f;
        }

        private static RectTransform Scroll(string name, RectTransform parent, float y, float height)
        {
            var back = Img(name, parent, new Color(0f, 0f, 0f, 0.2f));
            back.raycastTarget = true;
            Place(back.rectTransform, 0f, y, ListWidth, height);
            back.gameObject.AddComponent<RectMask2D>();
            var list = Rect("List", back.transform, new Vector2(0f, 1f), new Vector2(0f, 1f), Vector2.zero, new Vector2(ListWidth, height));
            var scroll = back.gameObject.AddComponent<ScrollRect>();
            scroll.content = list;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.inertia = false;
            scroll.scrollSensitivity = RowHeight;
            return list;
        }

        private void End(RectTransform list) =>
            list.sizeDelta = new Vector2(ListWidth, Mathf.Max(((RectTransform)list.parent).sizeDelta.y, -_y));

        private static void Empty(Transform parent)
        {
            for (var i = parent.childCount - 1; i >= 0; i--)
            {
                var child = parent.GetChild(i).gameObject;
                child.SetActive(false); // it is there until the end of the frame
                if (Application.isPlaying)
                {
                    UnityEngine.Object.Destroy(child);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(child);
                }
            }
        }
    }
}
