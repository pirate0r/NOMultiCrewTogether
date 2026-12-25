using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>Plain has no crew to show.</summary>
    internal enum WindowKind { Plain, Pilot, Crew, List }

    internal enum Page { Status, Invites, Manage, Keys, Options }

    /// <summary>
    /// The crew window: who sits where and does what, who may join, and for the pilot who runs what. A player without an
    /// aircraft gets the list of aircraft to join. The game goes on as normal behind it.
    /// </summary>
    internal static class CrewWindow
    {
        /// <summary>A bit the game doesn't use, so its own menus and this window don't release each other's mouse.</summary>
        private const CursorFlags OurCursor = (CursorFlags)0x4000;

        private const int WindowId = 0x4E4F4D43;
        private const float Width = 400f;
        private const float ButtonWidth = 58f;
        private const float SeatWidth = 96f;
        private const float PlayerWidth = 74f;
        private const float UsingWidth = 110f;

        private const float NumberWidth = 24f;
        /// <summary>A seat's button among the system and weapon rows, by the seat's number.</summary>
        private const float SeatButtonWidth = 30f;
        private static GUIStyle noWrap;
        private static GUIStyle NoWrap => noWrap ??= new GUIStyle(GUI.skin.label) { wordWrap = false };

        private static readonly DockedPanel panel = new DockedPanel(WindowId, Width, () => OptionsPage.WindowX, () => OptionsPage.WindowY);
        private static bool open;
        private static Page page;
        private static WindowKind kind;
        private static bool cursorFreed;

        /// <summary>The place whose number is being chosen, or -1.</summary>
        private static int numbering = -1;

        private static int mouseFrame = -1;
        private static bool hasMouse;

        public static void Toggle(WindowKind wanted)
        {
            if (open)
            {
                Close();
                return;
            }
            open = true;
            kind = wanted;
            panel.Place();
            page = Pages()[0];
            numbering = -1;
            if (kind == WindowKind.List)
                JoinList.Opened();
            // Nobody may have joined yet, and the host only keeps a crew once there's something to keep.
            else if (kind == WindowKind.Pilot)
                CrewClient.Send(CrewAction.OpenWindow);
        }

        public static void Close()
        {
            if (!open)
                return;
            open = false;
            KeyPage.Cancel();
            FreeMouse();
            panel.SavePlace();
        }

        /// <summary>Every frame. Closes the window once the player isn't the one it's for any more.</summary>
        public static void Update(WindowKind now)
        {
            if (now != kind)
                Close();
            HasMouse();
            FreeMouse();
            if (open && kind == WindowKind.List)
                JoinList.Refresh();
        }

        public static bool IsOpen => open;

        /// <summary>On the right, just under the crew list when it shows; at the top when it doesn't. Kept on screen by the panel.</summary>
        private static Vector2? UnderList()
        {
            if (!OptionsPage.WindowUnderList.Value)
                return null;
            float y = CrewHud.Shown ? DockedPanel.Units(new Vector2(0f, CrewHud.Panel.Pixels.yMax)).y : 0f;
            return new Vector2(DockedPanel.ScreenUnits.x, y);
        }

        static CrewWindow()
        {
            panel.Follow = UnderList;
            panel.Dragged = () => OptionsPage.WindowUnderList.Value = false;
        }

        /// <summary>Whether the mouse is on this window or the crew list, so a click isn't for what's behind.</summary>
        public static bool MouseOnWindows => OnWindows();

        private static void FreeMouse()
        {
            ClickShield.Set(open ? panel.Pixels : (Rect?)null, open && CrewHud.Shown ? CrewHud.Panel.Pixels : (Rect?)null);
            if (cursorFreed == open)
                return;
            cursorFreed = open;
            CursorManager.SetFlag(OurCursor, cursorFreed);
        }

        /// <summary>Over this window or the crew list, which can be moved while this is open.</summary>
        private static bool OnWindows() => open && (panel.UnderMouse || (CrewHud.Shown && CrewHud.Panel.UnderMouse));

        /// <summary>
        /// Over anything of this mod's that takes the mouse: the windows, and the map on a back screen, so a drag or a click
        /// on it doesn't also turn the view or pull the trigger.
        /// </summary>
        private static bool PointerOver() => OnWindows() || (open && BackScreens.MapHasMouse());

        /// <summary>A mouse button went down on the window. Until it's let go of, the game doesn't get it.</summary>
        public static bool HasMouse()
        {
            if (mouseFrame == Time.frameCount)
                return hasMouse;
            mouseFrame = Time.frameCount;
            if (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2))
                hasMouse = PointerOver();
            else if (!Enumerable.Range(0, 3).Any(button => Input.GetMouseButton(button) || Input.GetMouseButtonUp(button)))
                hasMouse = false;
            return hasMouse;
        }

        private static bool OnlyOurCursor => cursorFreed && CursorManager.GetFlags() == OurCursor;

        /// <summary>
        /// For the view: with only this window up, the mouse is the window's while it's over it or held from there, and the
        /// game's everywhere else.
        /// </summary>
        public static bool CursorInUse() => Cursor.visible && (!OnlyOurCursor || PointerOver() || HasMouse());

        /// <summary>For the trigger, which may well be a key or on a stick.</summary>
        public static bool CursorStopsFire() => Cursor.visible && (!OnlyOurCursor || HasMouse());

        public static void Draw()
        {
            if (!open)
                return;
            CrewLook.SetOpacity(OptionsPage.Opacity.Value);
            panel.Draw(CrewLook.Window, Contents, true);
        }

        private static List<Page> Pages()
        {
            var pages = new List<Page>();
            if (kind != WindowKind.List)
                pages.Add(Page.Status);
            if (kind != WindowKind.Plain)
                pages.Add(Page.Invites);
            if (kind == WindowKind.Pilot || ManagesForAi())
                pages.Add(Page.Manage);
            pages.Add(Page.Keys);
            pages.Add(Page.Options);
            return pages;
        }

        /// <summary>The player who handed the aircraft to the AI and crews it: they see to the crew as the pilot
        /// did.</summary>
        private static bool ManagesForAi() =>
            kind == WindowKind.Crew && CrewClient.Crew is Crew crew && GameManager.GetLocalPlayer(out Player me) && crew.HandedOverBy(me.NetId);

        private static string PageName(Page which) => which == Page.Status ? "Crew status" : which == Page.Manage ? "Manage crew"
            : which == Page.Invites && kind == WindowKind.List ? "Join a crew" : which.ToString();

        /// <summary>How many things on a page wait for an answer.</summary>
        private static int WaitingOn(Page which) =>
            which == Page.Invites ? kind == WindowKind.List ? CrewClient.Invites.Length : kind == WindowKind.Pilot ? CrewClient.Crew?.Pending.Count ?? 0 : 0
            : which == Page.Manage ? CrewClient.Crew?.Asking.Count ?? 0 : 0;

        private static void Contents()
        {
            Crew? crew = CrewClient.Crew;
            Aircraft aircraft = null!;
            bool crewed = (kind == WindowKind.Pilot || kind == WindowKind.Crew) && crew != null && CrewRules.TryGetAircraft(crew.AircraftId, out aircraft);

            GUILayout.BeginHorizontal(CrewLook.Bar);
            GUILayout.Label(crewed ? aircraft.definition.unitName : Plugin.Name, CrewLook.Title);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button($"Close [{CrewKeys.Window.Value}]"))
                Close();
            GUILayout.EndHorizontal();
            if (SelfCheck.Broken.Count > 0)
                Heading("The game has changed, and these won't work: " + string.Join(", ", SelfCheck.Broken), urgent: true);
            foreach (string note in OtherMods.Notes().Where(n => n.Length > 0))
                GUILayout.Label(note, CrewLook.Note);

            GUILayout.BeginHorizontal(CrewLook.Bar);
            foreach (Page which in Pages())
            {
                int waiting = WaitingOn(which);
                Color before = GUI.contentColor;
                if (waiting > 0)
                    GUI.contentColor = CrewLook.Orange;
                if (GUILayout.Toggle(page == which, waiting > 0 ? $"{PageName(which)}  {waiting}" : PageName(which), CrewLook.Tab) && page != which)
                {
                    KeyPage.Cancel();
                    page = which;
                    numbering = -1;
                    if (page == Page.Keys)
                        KeyPage.Opened();
                }
                GUI.contentColor = before;
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            GUILayout.BeginVertical(CrewLook.Page);
            if (page == Page.Keys)
                KeyPage.Contents();
            else if (page == Page.Options)
                OptionsPage.Contents();
            else if (kind == WindowKind.List)
                JoinList.Contents();
            else if (kind == WindowKind.Plain)
                GUILayout.Label(CrewClient.WhyNoCrew());
            else if (!crewed || !GameManager.GetLocalPlayer(out Player me))
                GUILayout.Label("Waiting for the host.");
            else if (page == Page.Status)
                Status(crew!, aircraft, me.NetId);
            else if (page == Page.Invites)
                Invites(crew!, me.NetId);
            else if (kind == WindowKind.Pilot || ManagesForAi())
                Manage(crew!, aircraft, me.NetId);
            else
                Status(crew!, aircraft, me.NetId);
            GUILayout.EndVertical();
        }

        private static void Heading(string text, bool urgent = false) => GUILayout.Label(text, urgent ? CrewLook.Urgent : CrewLook.Heading);

        private static bool Button(string text) => GUILayout.Button(text, GUILayout.Width(ButtonWidth));

        private static string You(uint id, uint me, string you = "You") => id == me ? you : CrewHud.NameOf(id);

        // ---- Crew status

        private static readonly List<(int Place, string Name, string Who, string Uses, string Locked)> StatusRows = new List<(int, string, string, string, string)>();
        private static float nextStatus, statusSeats;
        private static Aircraft? statusFor;

        private static void Status(Crew crew, Aircraft aircraft, uint me)
        {
            // Collected a few times a second, not on every GUI event.
            if (Event.current.type == EventType.Layout && (Time.unscaledTime >= nextStatus || statusFor != aircraft))
            {
                nextStatus = Time.unscaledTime + CrewHud.Refresh;
                statusFor = aircraft;
                StatusRows.Clear();
                // Wide enough for the longest seat name, so none goes onto a second line.
                statusSeats = SeatWidth;
                foreach ((int place, string name, uint holder) in Places(crew, aircraft))
                {
                    statusSeats = Mathf.Max(statusSeats, 17f + Mathf.Ceil(GUI.skin.label.CalcSize(new GUIContent(name)).x) + 10f);
                    StatusRows.Add((place, name, holder == 0 ? (place == Crew.PilotSeat && crew.AiPilot ? "AI" : "Empty") : You(holder, me),
                        holder == 0 ? "" : CrewHud.Using(crew, aircraft, holder),
                        holder == 0 ? "" : CrewHud.LockedOn(holder) is string locked && locked.Length > 0 ? locked : "Nothing"));
                }
            }
            float seats = statusSeats;
            GUILayout.BeginHorizontal(CrewLook.Row);
            GUILayout.Label("Seat", CrewLook.Small, GUILayout.Width(seats));
            GUILayout.Label("Player", CrewLook.Small, GUILayout.Width(PlayerWidth));
            GUILayout.Label("Using", CrewLook.Small, GUILayout.Width(UsingWidth));
            GUILayout.Label("Locked on", CrewLook.Small);
            GUILayout.EndHorizontal();
            foreach ((int place, string name, string who, string uses, string locked) in StatusRows)
            {
                GUILayout.BeginHorizontal(CrewLook.Row);
                GUILayout.BeginHorizontal(GUILayout.Width(seats));
                GUILayout.Label(place < crew.Numbers.Length ? Key(crew.Numbers[place]) : "", CrewLook.Number, GUILayout.Width(17f));
                GUILayout.Label(name, NoWrap);
                GUILayout.EndHorizontal();
                GUILayout.Label(who, GUILayout.Width(PlayerWidth));
                GUILayout.Label(uses, GUILayout.Width(UsingWidth));
                GUILayout.Label(locked);
                GUILayout.EndHorizontal();
            }
            Laser(crew, me);
            if (BackScreens.IsMedusa(aircraft))
            {
                // A try-out, see BackScreens.ShowMap.
                GUILayout.BeginHorizontal();
                GUILayout.Label("Big back screens show");
                GUILayout.FlexibleSpace();
                BackScreens.ShowMap = GUILayout.Toolbar(BackScreens.ShowMap ? 1 : 0, new[] { "Radar", "Map" }, GUILayout.Width(160f)) == 1;
                GUILayout.EndHorizontal();
                if (BackScreens.ShowMap)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("On the map: wheel zooms, drag moves", CrewLook.Small);
                    GUILayout.FlexibleSpace();
                    if (BackScreens.MapMoved && GUILayout.Button("Centre", GUILayout.Width(ButtonWidth)))
                        BackScreens.CentreMap();
                    GUILayout.EndHorizontal();
                }
            }
            if (kind == WindowKind.Crew)
            {
                Mine(crew, aircraft, me);
                LeaveButton(crew, aircraft, me);
            }
        }

        /// <summary>Getting out where it's done without ejecting, so nobody needs a key for it.</summary>
        private static void LeaveButton(Crew crew, Aircraft aircraft, uint me)
        {
            if (!crew.IsCrew(me) || crew.IsAway(me) || !CrewExit.CanLeave(crew, aircraft))
                return;
            GUILayout.Space(8f);
            if (GUILayout.Button("Leave the aircraft"))
                CrewClient.Send(CrewAction.Leave);
        }

        /// <summary>Who has how many of the laser's spots. The pilot moves them, crew can ask for one.</summary>
        private static void Laser(Crew crew, uint me)
        {
            if (crew.Guided.Length == 0)
                return;
            int total = crew.Laser.Total;
            Heading(total == 0 ? "Laser" : $"Laser: {total} spot{(total == 1 ? "" : "s")}, one for each target");
            if (total == 0)
            {
                GUILayout.Label("This aircraft has no working laser.", CrewLook.Note);
                return;
            }
            foreach (uint id in crew.Members.Where(id => id == crew.Pilot || crew.HoldsGuided(id) || crew.Laser.Of(id) > 0))
            {
                int spots = crew.Laser.Of(id);
                bool holds = crew.HoldsGuided(id);
                uint from = crew.Laser.Source(id);
                GUILayout.BeginHorizontal();
                int borrowed = crew.Laser.Borrowed(id);
                GUILayout.Label($"{You(id, me)}: {spots}{(borrowed > 0 ? $", {borrowed} borrowed" : "")}");
                int lent = crew.Laser.Lent(id);
                if (lent > 0)
                    GUILayout.Label($"{lent} lent out, back on a lock", CrewLook.Note);
                else if (holds && spots < total)
                    GUILayout.Label(spots == 0 ? "no laser spot to designate with" : $"degraded, {spots} of {total} targets at once", CrewLook.Note);
                GUILayout.FlexibleSpace();
                if (from != 0 && (kind == WindowKind.Pilot || crew.HandedOverBy(me)) && (holds || id == crew.Pilot))
                {
                    if (crew.LaserBusy.Contains(from))
                        GUILayout.Label($"Laser in use by {You(from, me, "you")}", CrewLook.Note);
                    else if (GUILayout.Button("Move 1 here"))
                        CrewClient.Send(CrewAction.MoveSpot, id);
                }
                else if (id == me && crew.Asking.Contains((me, CrewSystem.LaserSpot)))
                    GUILayout.Label("Asked", CrewLook.Note);
                else if (id == me && kind == WindowKind.Crew && !crew.AiPilot && crew.CanRun(me, CrewSystem.LaserSpot) && GUILayout.Button("Ask for a spot"))
                    CrewClient.Send(CrewAction.AskControl, 0, CrewSystem.LaserSpot);
                GUILayout.EndHorizontal();
            }
        }

        /// <summary>Every seat, then every turret that's a place of its own.</summary>
        private static IEnumerable<(int Place, string Name, uint Holder)> Places(Crew crew, Aircraft aircraft)
        {
            for (int seat = 0; seat < crew.Seats.Length; seat++)
                yield return (seat, CrewHud.SeatName(aircraft, seat), crew.Seats[seat]);
            for (int turret = 0; turret < Math.Min(crew.Turrets.Length, crew.Kinds.Length); turret++)
            {
                if (crew.Kinds[turret] == TurretKind.Manned)
                    yield return (crew.Seats.Length + turret, CrewRules.TurretName(aircraft, turret), crew.Turrets[turret]);
            }
        }

        private static string Key(uint number) => number == 0 ? "" : (number % Crew.NumberCount).ToString();

        /// <summary>What a crew member has, and what they can ask the pilot for.</summary>
        private static void Mine(Crew crew, Aircraft aircraft, uint me)
        {
            if (crew.IsAway(me))
            {
                // Sitting in a loaded one with the AI flying, the Drop buttons are here too.
                if (crew.AiPilot && crew.MountOf(me) >= 0)
                    Drones(crew, aircraft, me);
                GUILayout.Space(8f);
                if (GUILayout.Button("Back to your seat"))
                    CrewClient.Send(CrewAction.LeaveDrone);
                return;
            }
            // One page for both kinds of pilot. With the AI flying, crew take free systems and weapons themselves and give
            // them back to it; from a player they are asked for. The rows are the same.
            bool ai = crew.AiPilot;

            // The laser's spots aren't shared out with the AI flying.
            CrewSystem[] fitted = CrewRules.Fitted(aircraft).Where(system => !ai || system != CrewSystem.LaserSpot).ToArray();
            CrewSystem[] mine = fitted.Where(system => crew.Controls(me, system)).ToArray();
            int turret = crew.TurretOf(me);
            if (turret >= 0 || mine.Length > 0)
                Heading("Yours");
            if (turret >= 0)
                Yours(CrewRules.TurretName(aircraft, turret), "turret");
            foreach (CrewSystem system in mine)
            {
                if (!ai)
                {
                    Yours(CrewHud.SystemName(aircraft, system), "from the pilot");
                    continue;
                }
                GUILayout.BeginHorizontal();
                GUILayout.Label(CrewHud.SystemName(aircraft, system));
                GUILayout.FlexibleSpace();
                if (Button("Give back"))
                    CrewClient.Send(CrewAction.Release, 0, system);
                GUILayout.EndHorizontal();
            }

            CrewSystem[] others = fitted.Where(system => crew.CanRun(me, system) && !crew.Controls(me, system)).ToArray();
            if (others.Length > 0)
                Heading(ai ? "You can take" : "You can ask for");
            else if (!crew.InSystemSeat(me))
                GUILayout.Label("Systems and weapons go to crew in a seat. At a gun without one, you have the gun.", CrewLook.Small);
            foreach (CrewSystem system in others)
            {
                uint holder = crew.CrewMembers.FirstOrDefault(id => crew.Controls(id, system));
                string has = CrewHud.IsMany(aircraft, system) ? "them" : "it";
                GUILayout.BeginHorizontal();
                GUILayout.Label(CrewHud.SystemName(aircraft, system));
                // While the copilot flies, the AI is out of the seat's work altogether and uses none of it.
                GUILayout.Label(holder != 0 ? $"{CrewHud.NameOf(holder)} has {has}"
                    : !ai ? $"the pilot has {has}"
                    : crew.CrewControls(CrewSystem.FlightControl) ? $"nobody uses {has} while the copilot flies"
                    : $"the AI has {has}", CrewLook.Small);
                GUILayout.FlexibleSpace();
                if (ai)
                {
                    // Only what the AI still has: a crewmate gives theirs back first.
                    if (holder == 0 && Button("Take"))
                        CrewClient.Send(CrewAction.Take, 0, system);
                }
                else if (crew.Asking.Contains((me, system)))
                    GUILayout.Label("Asked", CrewLook.Note);
                else if (Button("Ask"))
                    CrewClient.Send(CrewAction.AskControl, 0, system);
                GUILayout.EndHorizontal();
            }
            Drones(crew, aircraft, me);
        }

        private static void Yours(string what, string from)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(what);
            GUILayout.FlexibleSpace();
            GUILayout.Label(from, CrewLook.Small);
            GUILayout.EndHorizontal();
        }

        /// <summary>The aircraft this one carries or dropped, each with a button to fly it.</summary>
        private static void Drones(Crew crew, Aircraft aircraft, uint me)
        {
            if (!HasDrones(crew))
                return;
            Heading($"{CrewHud.DroneName(aircraft, -1)}s"
                + (crew.DronesOff ? (crew.AiPilot ? ": turned off" : ": the pilot doesn't allow it")
                    : crew.SeatOf(me) < 0 ? ": only from a seat"
                    : crew.Controls(me, CrewSystem.FlightControl) ? ": give the controls back first" : ""));
            // With the AI flying, the player who handed it over has the pilot's switch, so they can't be locked out.
            if (crew.HandedOverBy(me))
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Crew fly the {CrewHud.DroneName(aircraft, -1)}s");
                GUILayout.FlexibleSpace();
                if (Choice("On", !crew.DronesOff))
                    CrewClient.Send(CrewAction.SetDrones, 1);
                if (Choice("Off", crew.DronesOff))
                    CrewClient.Send(CrewAction.SetDrones, 0);
                GUILayout.EndHorizontal();
            }
            for (int i = 0; i < crew.Loaded.Length; i++)
            {
                if (crew.Loaded[i] != Crew.Gone)
                    Drone($"{CrewHud.DroneName(aircraft, i)}, loaded", crew.Loaded[i], CrewAction.RideDrone, (uint)i);
            }
            foreach ((uint unit, uint pilot) in crew.Drones)
            {
                if (CrewRules.TryGetUnit(unit, out Unit drone))
                    Drone($"{drone.definition.unitName}, {UnitConverter.DistanceReading(Vector3.Distance(drone.transform.position, aircraft.transform.position))} away", pilot, CrewAction.FlyDrone, unit);
            }

            void Drone(string text, uint holder, CrewAction action, uint value)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(holder == 0 ? text : $"{text}: {CrewHud.NameOf(holder)}");
                GUILayout.FlexibleSpace();
                if (holder == 0 && crew.CanFlyDrone(me) && Button("Fly"))
                {
                    CrewClient.Send(action, value);
                    Close();
                }
                // With the AI flying, any loaded one, whoever sits in it.
                if (action == CrewAction.RideDrone && crew.CanDropDrone(me)
                    && GUILayout.Button("Drop", GUILayout.ExpandWidth(false)))
                    CrewClient.Drop(aircraft, (int)value);
                GUILayout.EndHorizontal();
            }
        }

        private static bool HasDrones(Crew crew) => crew.Drones.Count > 0 || crew.Loaded.Any(rider => rider != Crew.Gone);

        // ---- Invites

        private static void Invites(Crew crew, uint me)
        {
            bool pilot = kind == WindowKind.Pilot;
            // Whoever handed it to the AI still decides how many can join, and invites.
            bool sets = pilot || crew.HandedOverBy(me);
            GUILayout.BeginHorizontal();
            GUILayout.Label("People who can join");
            GUILayout.FlexibleSpace();
            if (!sets)
                GUILayout.Label(crew.Limit.ToString());
            for (int limit = 0; sets && limit <= crew.MaxCrew; limit++)
            {
                if (Choice(limit.ToString(), crew.Limit == limit))
                    CrewClient.Send(CrewAction.SetLimit, (uint)limit);
            }
            GUILayout.EndHorizontal();

            if (crew.Pending.Count > 0)
                Heading("Asking to join", pilot);
            foreach (uint id in crew.Pending)
            {
                if (pilot)
                    Request(CrewHud.NameOf(id), () => CrewClient.Send(CrewAction.Approve, id), () => CrewClient.Send(CrewAction.Deny, id));
                else
                    GUILayout.Label(CrewHud.NameOf(id));
            }

            if (sets)
            {
                Heading("Players you can invite");
                if (CrewClient.CanInvite.Length == 0 && crew.Invited.Count == 0)
                    GUILayout.Label("Nobody right now.");
                foreach (uint id in CrewClient.CanInvite)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(CrewHud.NameOf(id));
                    GUILayout.FlexibleSpace();
                    if (Button("Invite"))
                        CrewClient.Send(CrewAction.Invite, id);
                    GUILayout.EndHorizontal();
                }
            }
            else if (crew.Invited.Count > 0)
                Heading("Invited by the pilot");
            foreach (uint id in crew.Invited)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(CrewHud.NameOf(id));
                GUILayout.FlexibleSpace();
                if (sets)
                    GUILayout.Label("Invited", CrewLook.Note);
                GUILayout.EndHorizontal();
            }
        }

        private static void Request(string text, Action accept, Action deny)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(text);
            GUILayout.FlexibleSpace();
            if (Button("Accept"))
                accept();
            if (Button("Deny"))
                deny();
            GUILayout.EndHorizontal();
        }

        // ---- Manage crew

        /// <summary>
        /// The pilot's page. Whoever handed the aircraft to the AI has its seats and the laser's spots: the crew take
        /// systems and weapons from the AI themselves, so there is nothing to hand over or to answer.
        /// </summary>
        private static void Manage(Crew crew, Aircraft aircraft, uint me)
        {
            bool pilot = kind == WindowKind.Pilot;
            // First, so they can't be missed.
            if (pilot && crew.Asking.Count > 0)
                Heading("Waiting for you", true);
            foreach ((uint player, CrewSystem system) in pilot ? crew.Asking.ToArray() : Array.Empty<(uint, CrewSystem)>())
                Request($"{CrewHud.NameOf(player)} asks for the {CrewHud.SystemName(aircraft, system, true)}",
                    () => HandOver.Give(crew, aircraft, system, player), () => CrewClient.Send(CrewAction.DenyControl, player, system));

            if (pilot)
                HandOverAll(crew, aircraft);
            Heading("Seats");
            string remove = CrewRules.OnGround(aircraft) ? "Remove" : CrewExit.HasCapsule(aircraft) ? "Cut air" : "Eject";
            foreach ((int place, string name, uint holder) in Places(crew, aircraft))
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"{name}: {(holder == 0 ? (place == Crew.PilotSeat && crew.AiPilot ? "AI" : "empty") : You(holder, me, "you"))}");
                GUILayout.FlexibleSpace();
                GUILayout.Label("Number", CrewLook.Small);
                if (GUILayout.Button(Key(crew.Numbers[place]), GUILayout.Width(NumberWidth)))
                    numbering = numbering == place ? -1 : place;
                if (holder == 0 && OptionsPage.FillSeats.Value && CrewExit.CanEjectStandIn(crew, aircraft, place))
                {
                    if (Button("Eject"))
                        CrewClient.Send(CrewAction.EjectStandIn, (uint)place);
                }
                else if (holder == 0 || holder == me)
                    GUILayout.Space(ButtonWidth + 4f);
                else if (Button(remove))
                    CrewClient.Send(CrewAction.Kick, holder);
                GUILayout.EndHorizontal();
                if (numbering == place)
                    ChooseNumber(crew, place);
            }

            if (!pilot)
            {
                Laser(crew, me);
                return;
            }
            CrewSystem[] fitted = CrewRules.Fitted(aircraft).ToArray();
            Heading("Systems");
            foreach (CrewSystem system in fitted.Where(s => Crew.StationOf(s) < 0))
                Permission(crew, aircraft, system);
            if (HasDrones(crew))
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label($"Crew fly the {CrewHud.DroneName(aircraft, -1)}s");
                GUILayout.FlexibleSpace();
                if (Choice("On", !crew.DronesOff))
                    CrewClient.Send(CrewAction.SetDrones, 1);
                if (Choice("Off", crew.DronesOff))
                    CrewClient.Send(CrewAction.SetDrones, 0);
                GUILayout.EndHorizontal();
            }
            CrewSystem[] weapons = fitted.Where(s => Crew.StationOf(s) >= 0).ToArray();
            if (weapons.Length > 0)
                Heading("Weapons");
            foreach (CrewSystem weapon in weapons)
                Permission(crew, aircraft, weapon);
            Laser(crew, me);
        }

        private static void HandOverAll(Crew crew, Aircraft aircraft)
        {
            Heading("Hand over");
            GUILayout.BeginHorizontal();
            if (OptionsPage.HandingOver.Value == HandOverBy.Remember)
            {
                GUILayout.Label($"Same as last time in the {aircraft.definition.unitName}");
                GUILayout.FlexibleSpace();
                GUILayout.Label(HandOver.HasMemory(aircraft) ? "remembered" : "nothing yet", CrewLook.Small);
            }
            else
            {
                uint[] able = crew.CrewMembers.Where(crew.InSystemSeat).ToArray();
                float widest = 270f / (able.Length + 1);
                GUILayout.Label("Everything but flying");
                GUILayout.FlexibleSpace();
                foreach (uint id in able)
                {
                    if (GUILayout.Button($"Hand all to {CrewHud.NameOf(id)}", GUILayout.MaxWidth(widest)))
                        HandOver.GiveAll(crew, aircraft, id);
                }
                if (GUILayout.Button("Take all back", GUILayout.MaxWidth(widest)))
                    HandOver.GiveAll(crew, aircraft, Crew.PilotOnly);
            }
            GUILayout.EndHorizontal();
        }

        /// <summary>The whole number row. One that's taken swaps.</summary>
        private static void ChooseNumber(Crew crew, int place)
        {
            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            for (uint number = 1; number <= Crew.NumberCount; number++)
            {
                if (!GUILayout.Toggle(crew.Numbers[place] == number, Key(number), GUI.skin.button, GUILayout.Width(NumberWidth)) || crew.Numbers[place] == number)
                    continue;
                CrewClient.Send(CrewAction.SetNumber, ((uint)place << 8) | number);
                numbering = -1;
            }
            GUILayout.EndHorizontal();
        }

        private static void Permission(Crew crew, Aircraft aircraft, CrewSystem system)
        {
            // A rearm on this PC can be a moment ahead of the host's word.
            if ((int)system >= crew.Permissions.Count)
                return;
            uint current = crew.Permissions[(int)system];
            GUILayout.BeginHorizontal();
            GUILayout.Label(CrewHud.SystemName(aircraft, system));
            GUILayout.FlexibleSpace();
            if (system == CrewSystem.FlightControl)
            {
                // The aircraft itself goes to a person, who has to ask again after leaving the copilot seat.
                uint[] able = crew.CrewMembers.Where(id => crew.CanRun(id, system) || id == current).ToArray();
                float widest = 270f / (able.Length + 1);
                Option("You", Crew.PilotOnly, widest);
                foreach (uint id in able)
                    Option(CrewHud.NameOf(id), id, widest);
            }
            else
            {
                // A seat each: whoever sits there runs it, also someone who sits down later. Each by its number in the Seats
                // list above, so the names of systems and weapons have room; a seat
                // without a number by its name.
                int[] seats = Enumerable.Range(Crew.CopilotSeat, crew.Seats.Length - Crew.CopilotSeat).Where(crew.IsSystemSeat).ToArray();
                Option("You", Crew.PilotOnly, ButtonWidth);
                foreach (int seat in seats)
                {
                    string number = seat < crew.Numbers.Length ? Key(crew.Numbers[seat]) : "";
                    if (number.Length > 0)
                        Option(number, Crew.InSeat(seat), SeatButtonWidth);
                    else
                        Option(CrewHud.SeatName(aircraft, seat), Crew.InSeat(seat), ButtonWidth);
                }
            }
            GUILayout.EndHorizontal();

            void Option(string text, uint to, float widest)
            {
                if (Choice(text, current == to, widest))
                    HandOver.Give(crew, aircraft, system, to);
            }
        }

        /// <summary>True when an option that wasn't chosen is clicked.</summary>
        public static bool Choice(string text, bool chosen, float widest = 150f) => GUILayout.Toggle(chosen, text, GUI.skin.button, GUILayout.MaxWidth(widest)) && !chosen;

        // ---- The game behind it

        /// <summary>The game turns the view with the mouse only while there's no pointer.</summary>
        [HarmonyPatch]
        private static class ViewGoesOn
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(CameraCockpitState), nameof(CameraCockpitState.UpdateState));
                yield return AccessTools.Method(typeof(CameraChaseState), nameof(CameraChaseState.UpdateState));
                yield return GameMembers.OrbitInputs();
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code, MethodBase original) =>
                Calls.Swap(code, AccessTools.PropertyGetter(typeof(Cursor), nameof(Cursor.visible)),
                    AccessTools.Method(typeof(CrewWindow), nameof(CursorInUse)), $"{original.DeclaringType?.Name}.{original.Name}");
        }

        /// <summary>
        /// The game zooms the cockpit view with the wheel, which is the map's while this window is open and a back screen
        /// shows the map.
        /// </summary>
        [HarmonyPatch(typeof(CameraCockpitState), nameof(CameraCockpitState.UpdateState))]
        private static class WheelIsTheMaps
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
                Calls.Swap(code, AccessTools.Method(typeof(Rewired.Player), nameof(Rewired.Player.GetAxis), new[] { typeof(string) }),
                    AccessTools.Method(typeof(WheelIsTheMaps), nameof(Axis)), "CameraCockpitState.UpdateState");

            private static float Axis(Rewired.Player input, string action) =>
                open && action == "Zoom View" && BackScreens.MapShown ? 0f : input.GetAxis(action);
        }

        /// <summary>The game's night vision key does nothing while any of its own menus has the pointer.</summary>
        [HarmonyPatch(typeof(NightVision), "BlockToggle")]
        private static class NightVisionGoesOn
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
                Calls.Swap(code, AccessTools.Method(typeof(CursorManager), nameof(CursorManager.GetFlags)),
                    AccessTools.Method(typeof(NightVisionGoesOn), nameof(OtherFlags)), "NightVision.BlockToggle");

            private static CursorFlags OtherFlags() => CursorManager.GetFlags() & ~OurCursor;
        }

        [HarmonyPatch(typeof(PilotPlayerState), "PlayerControls")]
        private static class TriggerGoesOn
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
                Calls.Swap(code, AccessTools.PropertyGetter(typeof(Cursor), nameof(Cursor.visible)),
                    AccessTools.Method(typeof(CrewWindow), nameof(CursorStopsFire)), "PilotPlayerState.PlayerControls");
        }

        /// <summary>The game lets players turn its own rule about firing with a pointer off.</summary>
        [HarmonyPatch(typeof(Pilot), nameof(Pilot.Fire))]
        private static class ClicksDontFire
        {
            private static bool Prefix(Pilot __instance) => !HasMouse() || !GameManager.IsLocalAircraft(__instance.aircraft);
        }

        /// <summary>The mouse also moves the game's virtual stick. Not while it's on the window.</summary>
        [HarmonyPatch(typeof(PilotPlayerState), "PlayerAxisControls")]
        private static class StickStaysPut
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
                Calls.Swap(code, AccessTools.Method(typeof(Rewired.Player), nameof(Rewired.Player.GetAxis), new[] { typeof(string) }),
                    AccessTools.Method(typeof(StickStaysPut), nameof(Axis)), "PilotPlayerState.PlayerAxisControls");

            private static float Axis(Rewired.Player input, string action) =>
                open && (action == "Pan View" || action == "Tilt View") && (PointerOver() || HasMouse()) ? 0f : input.GetAxis(action);
        }
    }
}
