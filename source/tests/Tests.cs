using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NOMultiCrewTogether;

int failed = 0, run = 0;
void Check(string name, bool ok) { run++; if (!ok) { failed++; Console.WriteLine("FAIL " + name); } }
Func<int, bool> any = _ => true;
const CrewSystem CM = CrewSystem.Countermeasures, Jam = CrewSystem.Jamming, Fly = CrewSystem.FlightControl;

// Medusa: pilot 1, four seats, no turrets
var c = new Crew(50, new[] { false, true, false, false }, new TurretKind[0], 1);
Check("limit starts at every crew seat", c.Limit == 3);
Check("can't seat someone who didn't ask", !c.Approve(2, any, any));
Check("ask", c.Request(2));
Check("can't ask twice", !c.Request(2));
Check("pilot can't ask", !c.Request(1));
Check("id 0 can't ask", !c.Request(0));
Check("asking doesn't seat", c.SeatOf(2) == -1 && !c.CrewMembers.Any());
Check("approve puts them in copilot", c.Approve(2, any, any) && c.SeatOf(2) == 1 && c.Pending.Count == 0);
c.Request(3);
Check("second goes to seat 2", c.Approve(3, any, any) && c.SeatOf(3) == 2);
Check("next skips taken seat", c.MoveNext(2, any, any) && c.SeatOf(2) == 3 && c.Seats[1] == 0);
Check("next wraps past the pilot", c.MoveNext(2, any, any) && c.SeatOf(2) == 1 && c.Pilot == 1);
Check("next skips dead seat", !c.MoveNext(2, s => s != 3, any) && c.SeatOf(2) == 1);
Check("pilot can't move", !c.MoveNext(1, any, any));
Check("stranger can't move", !c.MoveNext(9, any, any));
Check("pilot can't be removed", !c.Remove(1) && c.Pilot == 1);
Check("limit down to 2", c.SetLimit(2) && c.IsFull);
Check("full blocks asking", !c.Request(4));
Check("limit up reopens", c.SetLimit(3) && c.Request(4));
c.SetLimit(2);
Check("limit also blocks approving", !c.Approve(4, any, any) && c.Pending.Contains(4));
Check("lower limit keeps crew", c.SetLimit(0) && c.CrewMembers.Count() == 2);
Check("bad limits refused", !c.SetLimit(4) && !c.SetLimit(-1));
Check("waiting player can be dropped", c.Remove(4) && c.Pending.Count == 0);
Check("leave frees the seat", c.Remove(3) && c.Seats[2] == 0);

var ai = new Crew(60, new[] { false, true }, new TurretKind[0], 1);
Check("empty seats are nobody's", !ai.Controls(0, CM) && !ai.IsCrew(0));

TurretKind[] Fitted(int count) => new TurretKind[count];
TurretKind[] Doors(int count) => Enumerable.Repeat(TurretKind.Manned, count).ToArray();

// Chicane: the copilot starts with the chin turret, and picks the two pylon guns from the seat as well
// With the AI flying, what a seat holds and nobody sits in can be taken from another seat
var ait = new Crew(61, new[] { false, true, true }, new TurretKind[0], 1);
ait.PilotToCopilot(any, any); ait.Board(3, any, any);
Check("AI: taken goes to the seat", ait.SeatOf(1) == 1 && ait.SeatOf(3) == 2 && ait.Take(3, CM) && ait.Permissions[(int)CM] == Crew.InSeat(2) && !ait.Take(1, CM));
ait.Remove(3);
Check("AI: an empty seat's system can be taken from another seat", ait.Permissions[(int)CM] == Crew.InSeat(2) && ait.Take(1, CM) && ait.Controls(1, CM) && ait.Release(1, CM) && ait.Permissions[(int)CM] == Crew.PilotOnly);
var h = new Crew(70, new[] { false, true }, new[] { TurretKind.BuiltIn, TurretKind.Fitted, TurretKind.Fitted }, 1);
h.Request(2);
Check("built in: copilot gets it with the seat", h.Approve(2, any, any) && h.TurretOf(2) == 0 && h.SeatOf(2) == 1);
Check("built in: one crew member, not two", h.CrewMembers.Count() == 1 && h.IsFull);
h.SetPermission(CM, 2);
h.Ask(2, CrewSystem.FlightControl);
Check("pick: another gun, keeps the seat, its systems and the question", h.SelectTurret(2, 1, any) && h.TurretOf(2) == 1 && h.Turrets[0] == 0 && h.SeatOf(2) == 1 && h.Controls(2, CM) && h.Asking.Contains((2, CrewSystem.FlightControl)));
Check("pick: not the one they have", !h.SelectTurret(2, 1, any));
Check("pick: not a broken one, keeps theirs", !h.SelectTurret(2, 2, i => i != 2) && h.TurretOf(2) == 1);
Check("pick: none, so the pilot can have it", h.SelectTurret(2, -1, any) && h.TurretOf(2) == -1 && h.SeatOf(2) == 1 && !h.SelectTurret(2, -1, any));
Check("pick: not one that isn't there", !h.SelectTurret(2, 3, any));
Check("pick: not the pilot, a stranger or nobody", !h.SelectTurret(1, 0, any) && !h.SelectTurret(9, 0, any) && !h.SelectTurret(0, 0, any));
Check("next: picked guns aren't places", !h.MoveNext(2, any, any) && h.SeatOf(2) == 1);
h.ResetTurrets(Fitted(0), any, any);
Check("turrets removed", h.TurretOf(2) == -1 && h.SeatOf(2) == 1);
h.ResetTurrets(new[] { TurretKind.BuiltIn }, any, any);
Check("built in: back after rearming", h.TurretOf(2) == 0 && h.SeatOf(2) == 1);
Check("built in: leaving frees both", h.Remove(2) && h.Turrets[0] == 0 && h.Seats[1] == 0);

var bi = new Crew(71, new[] { false, true, true }, new[] { TurretKind.BuiltIn, TurretKind.Fitted }, 1);
bi.Request(2); bi.Request(3); bi.Approve(2, any, any); bi.Approve(3, any, any); bi.Remove(2);
Check("built in: comes with the copilot seat when moving there", bi.MoveNext(3, any, any) && bi.SeatOf(3) == 1 && bi.TurretOf(3) == 0);
bi.MoveNext(3, any, any); bi.SelectTurret(3, 1, any);
Check("built in: not over one they picked", bi.MoveNext(3, any, any) && bi.SeatOf(3) == 1 && bi.TurretOf(3) == 1 && bi.Turrets[0] == 0);

Check("next place: says where without going", bi.NextPlace(3, any, any) == (2, -1) && bi.SeatOf(3) == 1);
Check("next place: none when the others are lost, or for a stranger", bi.NextPlace(3, s => s != 2, any) == null && bi.NextPlace(9, any, any) == null);

// Cricket: one gun under the belly
var cr = new Crew(72, new[] { false, true }, Fitted(1), 1);
cr.Request(2); cr.Approve(2, any, any); cr.SetPermission(Fly, 2);
Check("fitted: starts without it, so the pilot has it", cr.TurretOf(2) == -1);
Check("fitted: from the seat, also while flying", cr.SelectTurret(2, 0, any) && cr.SeatOf(2) == 1 && cr.Controls(2, Fly));
cr.SetDrones(new uint[] { 0 }, new uint[0]); cr.SetPermission(Fly, Crew.PilotOnly); cr.Ride(2, 0);
Check("fitted: not while away", cr.TurretOf(2) == -1 && !cr.SelectTurret(2, 0, any));

// Ibis: two seats, two door guns, and a pylon gun
var d = new Crew(75, new[] { false, true }, new[] { TurretKind.Manned, TurretKind.Manned, TurretKind.Fitted }, 1);
d.Request(2);
Check("door guns: starts in the seat", d.Approve(2, any, any) && d.SeatOf(2) == 1 && d.TurretOf(2) == -1);
Check("door guns: can't be picked from the seat", !d.SelectTurret(2, 0, any) && d.SelectTurret(2, 2, any));
d.SetPermission(Fly, 2);
Check("door guns: next is the first gun, pilot flies", d.MoveNext(2, any, any) && d.TurretOf(2) == 0 && d.SeatOf(2) == -1 && !d.CrewControls(Fly));
Check("door guns: gives up the pylon gun, and can't pick it there", d.Turrets[2] == 0 && !d.SelectTurret(2, 2, any) && !d.SelectTurret(2, -1, any));
Check("door guns: still aboard and full", d.IsCrew(2) && d.IsFull);
Check("door guns: the second", d.MoveNext(2, any, any) && d.TurretOf(2) == 1 && d.Turrets[0] == 0);
Check("door guns: the seat, has to ask again", d.MoveNext(2, any, any) && d.SeatOf(2) == 1 && d.TurretOf(2) == -1 && !d.Controls(2, Fly) && !d.CrewControls(Fly));
d.MoveNext(2, any, any);
Check("door guns: not back to a dead copilot's seat", d.MoveNext(2, s => false, any) && d.TurretOf(2) == 1);
Check("door guns: a broken one is skipped", d.MoveNext(2, any, i => i != 0) && d.SeatOf(2) == 1 && d.MoveNext(2, any, i => i != 0) && d.TurretOf(2) == 1);
d.ResetTurrets(Fitted(0), any, any);
Check("door guns: removed, back in the seat", d.SeatOf(2) == 1 && d.TurretOf(2) == -1);

// Tarantula: pilot 1, copilot, WSO, three turrets
var t = new Crew(80, new[] { false, true, true }, Fitted(3), 1);
t.Request(2); t.Request(3);
t.Approve(2, any, any); t.Approve(3, any, any);
Check("starts in seats, no turret", t.TurretOf(2) == -1 && t.SeatOf(2) == 1 && t.SeatOf(3) == 2);
Check("starts pilot only", Enumerable.Range(0, 4).All(s => !t.CrewControls((CrewSystem)s)));
Check("hand to a player", t.SetPermission(CM, 2) && t.Controls(2, CM) && !t.Controls(3, CM) && t.CrewControls(CM));
Check("each system is separate", !t.CrewControls(CrewSystem.Radar) && !t.CrewControls(Jam));
Check("copilot picks a turret and keeps the systems", t.SelectTurret(2, 0, any) && t.SeatOf(2) == 1 && t.Controls(2, CM));
Check("one person per turret", !t.SelectTurret(3, 0, any) && t.SelectTurret(3, 1, any) && t.SeatOf(3) == 2);
t.Remove(3);
Check("a picked turret comes along to the next seat", t.MoveNext(2, any, any) && t.SeatOf(2) == 2 && t.TurretOf(2) == 0);
t.SelectTurret(2, -1, any); t.Request(3); t.Approve(3, any, any);
// Handed to a player means handed to their seat.
Check("a hand-over is to the seat", t.Permissions[(int)CM] == Crew.InSeat(1));
Check("whoever takes the seat gets what it has", t.SeatOf(3) == 1 && t.Controls(3, CM));
Check("and whoever left it doesn't keep it", t.SeatOf(2) == 2 && !t.Controls(2, CM));
Check("WSO seat runs systems too", t.SetPermission(CM, Crew.InSeat(2)) && t.Controls(2, CM) && !t.Controls(3, CM) && t.SetPermission(CM, 2) == false);
Check("no handing to a seat that isn't there, nor the aircraft to a seat", !t.SetPermission(CM, Crew.InSeat(7)) && !t.SetPermission(Fly, Crew.InSeat(1)));
Check("anyone in the seats", t.SetPermission(Jam, Crew.AnyoneInSeat) && t.Controls(2, Jam) && t.Controls(3, Jam));
Check("flight control is for the copilot seat only", t.SetPermission(Fly, Crew.AnyoneInSeat) && t.Controls(3, Fly) && !t.Controls(2, Fly));
Check("pilot never counts as crew control", !t.Controls(1, Jam));
Check("can't hand to a stranger", !t.SetPermission(CM, 9));
Check("can't hand to the pilot by id", !t.SetPermission(CM, 1));
Check("take it back", t.SetPermission(CM, Crew.PilotOnly) && !t.CrewControls(CM));
t.SetPermission(CM, 2);
t.Remove(2);
Check("leaving leaves it with the seat, and the pilot runs it while that's empty", t.Permissions[(int)CM] == Crew.InSeat(2) && !t.CrewControls(CM));
Check("leaving keeps 'anyone'", t.Permissions[(int)Jam] == Crew.AnyoneInSeat);

// The copilot takes over when the pilot is lost
var o = new Crew(81, new[] { false, true, true }, Doors(3), 1);
Check("takeover: nobody to", o.Successor == 0 && !o.TakeOver());
o.Request(2); o.Request(3); o.Approve(2, any, any); o.Approve(3, any, any);
o.SetPermission(CM, 2); o.SetPermission(Fly, 2); o.SetPermission(Jam, 3);
Check("takeover: the copilot", o.Successor == 2);
Check("takeover: still them at a turret", o.MoveNext(2, any, any) && o.TurretOf(2) == 0 && o.Successor == 2);
Check("takeover: and at the next turret", o.MoveNext(2, any, any) && o.TurretOf(2) == 1 && o.Successor == 2);
Check("takeover: becomes the pilot", o.TakeOver() && o.Pilot == 2 && o.Seats[1] == 0 && o.TurretOf(2) == -1 && !o.IsCrew(2));
Check("takeover: the WSO stays with their systems", o.SeatOf(3) == 2 && o.Controls(3, Jam) && !o.Controls(2, CM) && !o.CrewControls(CM) && o.Permissions[(int)CM] == Crew.InSeat(1));
Check("takeover: not by a WSO", o.Successor == 0 && !o.TakeOver() && o.Pilot == 2);
Check("takeover: someone else takes the seat", o.MoveNext(3, any, any) && o.Successor == 0);
var o2 = new Crew(82, new[] { false, true, true }, Doors(1), 1);
o2.Request(2); o2.Request(3); o2.Approve(2, any, any); o2.Approve(3, any, any);
o2.MoveNext(2, any, any);
Check("takeover: whoever sits in the copilot seat comes first", o2.MoveNext(3, any, any) && o2.SeatOf(3) == 1 && o2.Successor == 3);
o2.SetPermission(Fly, Crew.AnyoneInSeat);
Check("takeover: flight control is the new pilot's", o2.TakeOver() && o2.Pilot == 3 && o2.TurretOf(2) == 0 && o2.Permissions[(int)Fly] == Crew.PilotOnly);
Check("takeover: the first copilot is still next", o2.Successor == 2);
var o3 = new Crew(83, new[] { false, true, true }, new[] { TurretKind.Manned, TurretKind.Fitted }, 1);
o3.Request(2); o3.Request(3); o3.Approve(2, any, any); o3.Approve(3, any, any);
Check("takeover: not by a WSO with a turret", o3.SelectTurret(3, 1, any) && o3.Remove(2) && o3.Successor == 0);
o3.Request(2); o3.Approve(2, any, any); o3.MoveNext(2, any, any);
o3.Remove(3); o3.ResetTurrets(new[] { TurretKind.Manned, TurretKind.Fitted }, s => s != 1, any);
Check("takeover: nor by whoever was copilot before rearming", o3.SeatOf(2) == 2 && o3.SelectTurret(2, 1, any) && o3.Successor == 0);

// A seat the rules give no systems (none in the game since every crew seat got them, the Crew class still honours it)
var m3 = new Crew(90, new[] { false, true, false }, Fitted(1), 1);
m3.Request(2); m3.Request(3); m3.Approve(2, any, any); m3.Approve(3, any, any);
m3.SetPermission(CM, 3);
Check("loadmaster seat runs nothing", !m3.Controls(3, CM) && !m3.InSystemSeat(3) && m3.InSystemSeat(2));

// Weapons, numbers, and telling taps from holds
var w = new Crew(98, new[] { false, true, true, false }, new[] { TurretKind.Fitted, TurretKind.Manned }, 1);
foreach (uint p in new uint[] { 2, 3, 4 }) { w.Request(p); w.Approve(p, any, any); }
CrewSystem A = Crew.Weapon(0), B = Crew.Weapon(1);
Check("weapons: none known, none to hand over", !w.SetPermission(A, 2) && !w.Ask(2, A));
Check("weapons: known once", w.SetWeapons(new[] { "a", "b" }) && !w.SetWeapons(new[] { "a", "b" }) && w.Permissions.Count == Crew.SystemCount + 2);
Check("weapons: handed to the WSO", w.SetPermission(A, 3) && w.Controls(3, A) && !w.Controls(2, A) && !w.Controls(3, B) && w.CrewControls(A));
Check("weapons: not out of a seat for it", w.SetPermission(B, 4) && !w.Controls(4, B) && !w.Ask(4, A));
Check("weapons: copilot asks, once, and not for their own", w.Ask(2, A) && !w.Ask(2, A) && !w.Ask(3, A));
Check("weapons: a rearm keeps what's still there", w.SetWeapons(new[] { "c", "", "a" }) && w.Controls(3, Crew.Weapon(2)) && !w.CrewControls(A)
    && w.Asking.SequenceEqual(new[] { (2u, Crew.Weapon(2)) }));
Check("weapons: two of a kind stay apart", w.SetWeapons(new[] { "a", "a" }) && w.Controls(3, A) && !w.CrewControls(B));
Check("weapons: gone drops the question", w.SetWeapons(new[] { "c" }) && w.Asking.Count == 0 && !w.CrewControls(A));
Check("weapons: systems stay through a rearm", w.SetPermission(CM, 2) && w.SetWeapons(new string[0]) && w.Controls(2, CM) && !w.Controls(2, Crew.Weapon(200)));
Check("numbers: seats first, then guns at a window", w.Numbers.SequenceEqual(new uint[] { 1, 2, 3, 4, 0, 5 }));
Check("numbers: lead to whoever sits there", w.PlayerAt(1) == 1 && w.PlayerAt(3) == 3 && w.PlayerAt(5) == 0 && w.PlayerAt(0) == 0 && w.NumberOf(3) == 3);
Check("numbers: taken ones swap", w.SetNumber(1, 3) && w.PlayerAt(3) == 2 && w.PlayerAt(2) == 3);
Check("numbers: 0 on the keyboard is 10", w.SetNumber(0, 10) && w.PlayerAt(10) == 1 && w.PlayerAt(1) == 0);
Check("numbers: not past the row, for no place, or the same", !w.SetNumber(0, 11) && !w.SetNumber(0, 0) && !w.SetNumber(6, 1) && !w.SetNumber(-1, 1) && !w.SetNumber(4, 1) && !w.SetNumber(0, 10));
w.ResetTurrets(new[] { TurretKind.Manned, TurretKind.Manned }, any, any);
Check("numbers: a rearm numbers the guns anew, the seats keep theirs", w.Numbers.SequenceEqual(new uint[] { 10, 3, 2, 4, 1, 5 }));

Crew Two()
{
    var two = new Crew(1, new[] { false, true }, new TurretKind[0], 1);
    two.Request(2); two.Approve(2, any, any); two.SetWeapons(new[] { "a", "b", "gun" });
    return two;
}
Func<IReadOnlyDictionary<uint, int>, bool> free = _ => true, held = _ => false;
uint[] one = { 0 }, both = { 0, 1 };
string Spots(Crew of) => $"{of.Laser.Of(1)}/{of.Laser.Of(2)}";
foreach (int n in new[] { 1, 2, 4 })
{
    Crew l = Two();
    l.ShareLaser(n, both, free);
    Check($"laser {n}: starts with the pilot", Spots(l) == $"{n}/0" && !l.ShareLaser(n, both, free));
    l.SetPermission(Crew.Weapon(2), 2); l.ShareLaser(n, both, free);
    Check($"laser {n}: an unguided weapon changes nothing", Spots(l) == $"{n}/0" && !l.HoldsGuided(2));
    l.SetPermission(A, 2); l.ShareLaser(n, both, free);
    Check($"laser {n}: weapons divided", Spots(l) == (n == 1 ? "1/0" : $"{n / 2}/{n / 2}"));
    Check($"laser {n}: moved by hand, and it stays", l.MoveSpot(2, free) && !l.ShareLaser(n, both, free) && l.Laser.Of(2) == (n == 4 ? 3 : n));
    l.SetPermission(B, 2); l.ShareLaser(n, both, free);
    Check($"laser {n}: all the weapons, all the spots", Spots(l) == $"0/{n}");
    Check($"laser {n}: the pilot takes one back without a weapon for it", l.MoveSpot(1, free) && l.Laser.Of(1) == 1);
    l.SetPermission(A, 0); l.SetPermission(B, 0); l.ShareLaser(n, both, free);
    Check($"laser {n}: weapons back, spots back", Spots(l) == $"{n}/0" && !l.MoveSpot(2, free));
    l.SetPermission(A, 2); l.SetPermission(B, 2); l.ShareLaser(n, both, free); l.Remove(2); l.ShareLaser(n, both, held);
    Check($"laser {n}: whoever leaves loses them, missile or not", Spots(l) == $"{n}/0");
    Crew s1 = Two();
    s1.SetPermission(A, 2); s1.ShareLaser(n, one, free);
    Check($"laser {n}: the only kind goes with its spots", Spots(s1) == $"0/{n}");
    s1.ShareLaser(0, one, free);
    Check($"laser {n}: shot off", s1.Laser.Total == 0 && Spots(s1) == "0/0" && !s1.Ask(2, CrewSystem.LaserSpot));
}
Crew busy = Two();
busy.ShareLaser(2, one, free); busy.SetPermission(A, 2); busy.ShareLaser(2, one, held);
Check("laser busy: the weapon goes, the spots wait", busy.Controls(2, A) && Spots(busy) == "2/0" && busy.LaserBusy.SequenceEqual(new uint[] { 1 }));
Check("laser busy: not by hand either", !busy.MoveSpot(2, held) && Spots(busy) == "2/0");
Check("laser busy: one of the two can go", busy.ShareLaser(2, one, spots => spots.ContainsKey(1)) && Spots(busy) == "1/1");
Check("laser busy: the rest follows", busy.ShareLaser(2, one, free) && Spots(busy) == "0/2" && busy.LaserBusy.Length == 0);
busy.SetPermission(A, 0); busy.ShareLaser(2, one, held); busy.SetPermission(A, 2); busy.ShareLaser(2, one, free);
Check("laser busy: given back and again before it's done", Spots(busy) == "0/2");
busy.SetPermission(A, 0); busy.ShareLaser(2, one, held); busy.MoveSpot(1, free); busy.ShareLaser(2, one, free);
Check("laser busy: one by hand doesn't stop the other", Spots(busy) == "2/0");
Crew ask = Two();
ask.ShareLaser(1, both, free);
Check("laser ask: not without a weapon for it", !ask.Ask(2, CrewSystem.LaserSpot));
ask.SetPermission(A, 2); ask.ShareLaser(1, both, free);
Check("laser ask: once", ask.Ask(2, CrewSystem.LaserSpot) && !ask.Ask(2, CrewSystem.LaserSpot) && !ask.ShareLaser(1, both, free));
Check("laser ask: stays through a rearm", ask.SetWeapons(new[] { "b", "a" }) && ask.Asking.Count == 1 && ask.SetWeapons(new[] { "a", "b" }));
Check("laser ask: answered", ask.MoveSpot(2, free) && Spots(ask) == "0/1" && ask.Asking.Count == 0 && !ask.Ask(2, CrewSystem.LaserSpot));
ask.MoveSpot(1, free); ask.Ask(2, CrewSystem.LaserSpot); ask.SetPermission(A, 0);
Check("laser ask: gone with the weapon", ask.ShareLaser(1, both, free) && ask.Asking.Count == 0);
ask.SetPermission(A, 2); ask.ShareLaser(1, both, free); ask.TakeOver(); ask.ShareLaser(1, both, held);
Check("laser: the new pilot has it", ask.Pilot == 2 && ask.Laser.Of(2) == 1 && ask.Laser.Counts.Count == 1);
var three = new Crew(1, new[] { false, true, true }, new TurretKind[0], 1);
foreach (uint p in new uint[] { 2, 3 }) { three.Request(p); three.Approve(p, any, any); }
three.SetWeapons(new[] { "a", "b", "c" }); three.SetPermission(A, 2); three.SetPermission(B, 3); three.ShareLaser(2, new uint[] { 0, 1, 2 }, free);
Check("laser: more people than spots, the pilot first", Spots(three) == "1/1" && three.Laser.Of(3) == 0 && three.HoldsGuided(3));

// Two spots, the pilot and the copilot each with a guided weapon: one each.
Crew lend = Two();
lend.SetPermission(A, 2); lend.ShareLaser(2, both, free);
Func<uint, (int, bool)> Use(int pilot, bool pilotGuided, int crew, bool crewGuided) => id => id == 1 ? (pilot, pilotGuided) : (crew, crewGuided);
Check("lend: not with a target for each", !lend.ShareLaser(2, both, free, Use(1, true, 1, true)) && Spots(lend) == "1/1");
Check("lend: not without a guided weapon selected", !lend.ShareLaser(2, both, free, Use(0, true, 2, false)) && Spots(lend) == "1/1");
Check("lend: the pilot's idle one goes to the copilot", lend.ShareLaser(2, both, free, Use(0, true, 2, true)) && Spots(lend) == "0/2" && lend.Laser.Borrowed(2) == 1 && lend.Laser.Lent(1) == 1 && lend.Laser.Players.Length == 2);
Check("lend: and stays there", !lend.ShareLaser(2, both, free, Use(0, true, 3, true)));
Check("lend: the pilot can only move the one that isn't borrowed", lend.Laser.Source(2) == 0 && lend.Laser.Source(1) == 2);
Check("lend: a missile on its way keeps it", lend.ShareLaser(2, both, held, Use(1, true, 2, true)) && Spots(lend) == "0/2" && lend.Laser.Borrowed(2) == 0 && lend.LaserBusy.Contains(2u));
Check("lend: back when the pilot has locked something", lend.ShareLaser(2, both, free, Use(1, true, 2, true)) && Spots(lend) == "1/1" && lend.Laser.Lent(1) == 0);
var copy = new LaserSpots();
copy.Set(2, new uint[] { 1, 2 }, new uint[] { 0, 2 }, new uint[] { 0, 1 }, new uint[] { 1, 0 });
Check("lend: the same on the other PCs", copy.Of(2) == 2 && copy.Counts.Count == 1 && copy.Borrowed(2) == 1 && copy.Lent(1) == 1);
Check("lend: the other way too", lend.ShareLaser(2, both, free, Use(2, true, 0, true)) && Spots(lend) == "2/0" && lend.Laser.Borrowed(1) == 1);
Check("lend: back when it isn't used", lend.ShareLaser(2, both, free, Use(1, true, 0, true)) && Spots(lend) == "1/1" && lend.Laser.Borrowed(1) == 0);
Crew lend4 = Two();
lend4.SetPermission(A, 2); lend4.ShareLaser(4, both, free); lend4.ShareLaser(4, both, free, Use(1, true, 3, true));
Check("lend: only the idle ones", Spots(lend4) == "1/3" && lend4.Laser.Borrowed(2) == 1);
Check("lend: moving one by hand leaves the loan a loan", lend4.MoveSpot(1, free) && lend4.ShareLaser(4, both, free, Use(3, true, 1, true)) && Spots(lend4) == "3/1" && lend4.Laser.Borrowed(1) == 0);
lend4.Remove(2); lend4.ShareLaser(4, both, free, Use(0, true, 0, true));
Check("lend: all back when the copilot leaves", Spots(lend4) == "4/0" && lend4.Laser.Counts.Count == 1);

var memory = new SeatMemory("");
Check("memory: starts empty", memory.IsEmpty && memory.SeatOf("Radar") == SeatMemory.Nobody && memory.ToString() == "");
memory.Set("Radar", 1); memory.Set("AGM; x=2", 2); memory.Set("Jamming", SeatMemory.Anyone);
var read = new SeatMemory(memory.ToString());
Check("memory: the same after saving", read.SeatOf("Radar") == 1 && read.SeatOf("AGM; x=2") == 2 && read.SeatOf("Jamming") == SeatMemory.Anyone && read.ToString() == memory.ToString());
read.Set("Radar", SeatMemory.Nobody);
Check("memory: taken back is forgotten", read.SeatOf("Radar") == SeatMemory.Nobody && !read.ToString().Contains("Radar"));
Check("memory: a broken line does no harm", new SeatMemory("=1;x;y=;z=1").ToString() == "z=1");

Press Run(TapOrHold key, float from, float to)
{
    Press got = key.Update(true, true, from, 0.15f, 0.3f);
    for (float now = from + 0.01f; now < to; now += 0.01f)
    {
        Press next = key.Update(false, true, now, 0.15f, 0.3f);
        if (next != Press.None && got != Press.None) throw new Exception("reported twice");
        if (next != Press.None) got = next;
    }
    if (key.Update(false, false, to, 0.15f, 0.3f) != Press.None) throw new Exception("reported on release");
    return got;
}
var tap = new TapOrHold();
Check("tap: one does nothing", Run(tap, 1f, 1.05f) == Press.None);
Check("tap: two in time", Run(tap, 1.2f, 1.25f) == Press.DoubleTap);
Check("tap: a third starts over", Run(tap, 1.4f, 1.45f) == Press.None && Run(tap, 1.6f, 1.65f) == Press.DoubleTap);
Check("tap: too slow", Run(tap, 3f, 3.05f) == Press.None && Run(tap, 3.4f, 3.45f) == Press.None);
Check("hold: once", Run(tap, 5f, 6f) == Press.Hold);
Check("hold: isn't the first of two taps", Run(tap, 7f, 7.2f) == Press.Hold && Run(tap, 7.25f, 7.3f) == Press.None);
Check("hold: holding the second tap is still a double tap", Run(tap, 9f, 9.05f) == Press.None && Run(tap, 9.2f, 9.9f) == Press.DoubleTap);

// Nobody is ever in two places, and nobody is lost, whatever the order of events
var rng = new Random(1);
foreach (int seats in new[] { 2, 3, 4 })
{
    var x = new Crew(1, Enumerable.Range(0, seats).Select(s => s == 1).ToArray(), new[] { seats == 2 ? TurretKind.BuiltIn : TurretKind.Manned, TurretKind.Fitted, TurretKind.Manned }, 1);
    for (int i = 0; i < 200000; i++)
    {
        uint p = (uint)rng.Next(0, 7);
        Func<int, bool> usable = s => rng.Next(4) != 0;
        int before = x.CrewMembers.Count();
        switch (rng.Next(11))
        {
            case 0: x.Request(p); break;
            case 1: if (x.Approve(p, usable, usable) && before >= x.Limit) Check("approved over limit", false); break;
            case 2: x.MoveNext(p, usable, usable); if (x.CrewMembers.Count() != before) Check("move changed headcount", false); break;
            case 3: x.Remove(p); break;
            case 4: x.SetLimit(rng.Next(-1, 6)); break;
            case 5: x.ResetTurrets(Enumerable.Range(0, rng.Next(0, 5)).Select(_ => (TurretKind)rng.Next(3)).ToArray(), usable, usable); if (x.CrewMembers.Count() != before) Check("reset lost someone", false); break;
            case 7: x.SelectTurret(p, rng.Next(-1, 5), usable); if (x.CrewMembers.Count() != before) Check("picking a turret changed headcount", false); break;
            case 8: x.SetNumber(rng.Next(-1, 9), (uint)rng.Next(0, 12)); break;
            case 9: x.Ask(p, (CrewSystem)rng.Next(0, 8)); break;
            case 10: x.SetWeapons(Enumerable.Range(0, rng.Next(0, 4)).Select(_ => new[] { "", "a", "b", "c" }[rng.Next(4)]).ToArray()); break;
            case 6: x.SetPermission((CrewSystem)rng.Next(0, 8), rng.Next(3) == 0 ? Crew.AnyoneInSeat : p); break;
        }
        var seated = x.Seats.Where(s => s != 0).ToArray();
        var gunners = x.Turrets.Where(s => s != 0).ToArray();
        bool ok = seated.Distinct().Count() == seated.Length && gunners.Distinct().Count() == gunners.Length
            && x.Pilot == 1 && !x.Pending.Contains(0u) && !gunners.Contains(1u)
            && x.Pending.All(w => !x.IsCrew(w))
            && x.Numbers.Length == x.Seats.Length + x.Turrets.Length && x.Numbers.Where(n => n != 0).Distinct().Count() == x.Numbers.Count(n => n != 0)
            && x.Asking.All(a => x.CanRun(a.Player, a.System) && !x.IsAway(a.Player) && !x.Controls(a.Player, a.System)) && x.Asking.Distinct().Count() == x.Asking.Count
            && x.Permissions.All(w => w == 0 || w == Crew.AnyoneInSeat || x.IsCrew(w) || x.IsSystemSeat(Crew.SeatIn(w)))
            && Enumerable.Range(0, x.Turrets.Length).All(i => x.Turrets[i] == 0 || ((x.SeatOf(x.Turrets[i]) < 0) == (x.Kinds[i] == TurretKind.Manned)));
        if (!ok) { Check($"broken at {seats}/{i}", false); break; }
    }
    run++;
}

var inv = new Crew(95, new[] { false, true, false }, Fitted(0), 1);
Check("invite", inv.Invite(2) && inv.Invited.Contains(2));
Check("can't invite twice, the pilot or nobody", !inv.Invite(2) && !inv.Invite(1) && !inv.Invite(0));
Check("an invite doesn't seat or make them part of the crew", !inv.Has(2) && inv.SeatOf(2) == -1);
Check("accepting seats them without a second yes", inv.Approve(2, any, any) && inv.SeatOf(2) == 1 && inv.Invited.Count == 0);
Check("can't invite crew", !inv.Invite(2));
inv.Request(3);
Check("can't invite someone asking", !inv.Invite(3));
inv.Invite(4); inv.SetLimit(1);
Check("full blocks inviting and accepting", !inv.Invite(5) && !inv.Approve(4, any, any));
Check("a stranger can't accept", inv.SetLimit(2) && !inv.Approve(6, any, any));

var fs = new Crew(96, new[] { false, true, false, false }, Fitted(0), 1);
Check("free seats: all", fs.FreeSeats(any) == 3);
Check("free seats: not the broken one", fs.FreeSeats(s => s != 3) == 2);
fs.Request(2); fs.Approve(2, any, any);
Check("free seats: not taken ones", fs.FreeSeats(any) == 2);
fs.SetLimit(2);
Check("free seats: pilot's limit", fs.FreeSeats(any) == 1);
fs.SetLimit(0);
Check("free seats: never below 0", fs.FreeSeats(any) == 0);

var fc = new Crew(97, new[] { false, true, true }, Doors(1), 1);
fc.Request(2); fc.Request(3); fc.Approve(2, any, any); fc.Approve(3, any, any);
Check("control: WSO, pilot, stranger and nobody can't ask", !fc.Ask(3, Fly) && !fc.Ask(1, Fly) && !fc.Ask(9, Fly) && !fc.Ask(0, Fly));
Check("control: copilot asks once", fc.Ask(2, Fly) && !fc.Ask(2, Fly) && fc.Asking.Contains((2, Fly)));
Check("control: asking isn't having", !fc.CrewControls(Fly));
Check("control: handing over answers it", fc.SetPermission(Fly, 2) && fc.Controls(2, Fly) && fc.Asking.Count == 0);
Check("control: can't ask while flying", !fc.Ask(2, Fly));
Check("control: pilot takes it back", fc.SetPermission(Fly, Crew.PilotOnly) && !fc.CrewControls(Fly));
fc.Ask(2, Fly); fc.SetPermission(Fly, 3);
Check("control: handed to someone out of the seat doesn't answer it", fc.Asking.Contains((2, Fly)) && !fc.CrewControls(Fly));
Check("control: anyone in the seat answers it", fc.SetPermission(Fly, Crew.AnyoneInSeat) && fc.Asking.Count == 0 && fc.Controls(2, Fly));
Check("control: leaving the seat gives it back", fc.MoveNext(2, any, any) && fc.TurretOf(2) == 0 && !fc.CrewControls(Fly));
Check("control: back in the seat, has to ask again", fc.MoveNext(2, any, any) && fc.SeatOf(2) == 1 && !fc.Controls(2, Fly) && fc.Ask(2, Fly));
fc.SetPermission(Fly, Crew.PilotOnly); fc.Ask(2, Fly); fc.Remove(2);
Check("control: leaving drops the question", fc.Asking.Count == 0);
fc.Request(5); fc.Approve(5, any, any); fc.SetPermission(Fly, Crew.AnyoneInSeat);
Check("control: anyone in the seat flies", fc.SeatOf(5) == 1 && fc.Controls(5, Fly));
fc.Remove(5); fc.Request(6); fc.Approve(6, any, any);
Check("control: leaving the crew too, the next one has to ask", fc.SeatOf(6) == 1 && !fc.Controls(6, Fly) && fc.Ask(6, Fly));

var budget = new RequestBudget(10f, 30f);
Check("budget: 30 at once, then no more", Enumerable.Range(0, 100).Count(_ => budget.Spend(7, 5f)) == 30);
Check("budget: others have their own", budget.Spend(8, 5f));
Check("budget: refills 10 a second", Enumerable.Range(0, 100).Count(_ => budget.Spend(7, 6f)) == 10);
Check("budget: never over the maximum", Enumerable.Range(0, 100).Count(_ => budget.Spend(7, 900f)) == 30);
var inputs = new RequestBudget(60f, 90f);
Check("budget: normal input always fits", Enumerable.Range(0, 12000).All(i => inputs.Spend(7, i / 40f)));

// Kill rewards
var who = new Shooters();
who.Fired(2, 10f);
Check("shooters: one gunner", Shooters.Current(new[] { who })!.SequenceEqual(new uint[] { 2 }));
who.Fired(3, 11f);
Check("shooters: two gunners share", Shooters.Current(new[] { who })!.OrderBy(p => p).SequenceEqual(new uint[] { 2, 3 }));
who.Fired(0, 13.5f);
Check("shooters: whoever stopped is out, the pilot counts", Shooters.Current(new[] { who })!.OrderBy(p => p).SequenceEqual(new uint[] { 0, 3 }));
var other = new Shooters();
other.Fired(0, 20f);
Check("shooters: of guns that look alike, whoever fired lately", Shooters.Current(new[] { who, other })!.SequenceEqual(new uint[] { 0 }));
Check("shooters: no gun fits", Shooters.Current(new Shooters[0]) == null);
var ks = new KillShares();
ks.Add(50, new uint[] { 2 }, 30f);
ks.Add(50, new uint[] { 2, 3 }, 10f);
ks.Add(50, new uint[] { 0, 3 }, 10f);
ks.Add(51, new uint[] { 4 }, 5f);
Check("shares: own damage plus half of the shared", ks.Gunners(50)[2] == 35f && ks.Gunners(50)[3] == 10f);
Check("shares: the pilot's part isn't listed", !ks.Gunners(50).ContainsKey(0) && ks.Gunners(50).Count == 2);
Check("shares: by aircraft", ks.Gunners(51)[4] == 5f && ks.Gunners(99).Count == 0);
ks.Remove(50);
Check("shares: one aircraft starts over, the others don't", ks.Gunners(50).Count == 0 && ks.Gunners(51)[4] == 5f && ks.Aircraft.SequenceEqual(new uint[] { 51 }));

// Part 4: bodies and a lost pilot. Three seats, two fitted turrets.
var b4 = new Crew(70, new[] { false, true, true }, Doors(2), 1);
foreach (uint p in new uint[] { 2, 3 }) { b4.Request(p); b4.Approve(p, _ => true, _ => true); }
uint[] none = new uint[3];
uint[] at0 = b4.Bodies(none, _ => true);
Check("bodies: seats have their own", at0.SequenceEqual(new uint[] { 1, 2, 3 }));
while (b4.TurretOf(2) < 0) b4.MoveNext(2, _ => true, _ => true);
uint[] at1 = b4.Bodies(at0, _ => true);
Check("bodies: a gunner keeps the body they had", b4.SeatOf(2) < 0 && at1.SequenceEqual(new uint[] { 1, 2, 3 }));
Check("bodies: also when it's dead", b4.Bodies(at0, seat => seat != 1).SequenceEqual(new uint[] { 1, 2, 3 }));
b4.MoveNext(3, _ => true, _ => true);
Check("bodies: gives way when someone takes the seat", b4.SeatOf(3) != 1 || b4.Bodies(at1, _ => true).SequenceEqual(new uint[] { 1, 3, 2 }));
Check("bodies: nobody twice, nobody lost", b4.Bodies(at1, _ => true).OrderBy(p => p).SequenceEqual(new uint[] { 1, 2, 3 }));
Check("bodies: unknown before gets an empty one", b4.Bodies(none, _ => true).OrderBy(p => p).SequenceEqual(new uint[] { 1, 2, 3 }));
b4.Request(4); b4.SetPermission(CrewSystem.Radar, Crew.AnyoneInSeat); b4.Ask(2, CM);
b4.LosePilot();
Check("lost pilot: crew stay, nothing left to run or join", b4.Adrift && b4.Pilot == 0 && b4.IsCrew(2) && b4.IsCrew(3)
    && b4.Pending.Count == 0 && b4.Asking.Count == 0 && !b4.CrewControls(CrewSystem.Radar));
Check("nobody flies: not into a broken copilot seat", !b4.SitAsCopilot(3, _ => false) && b4.Adrift);
if (b4.Seats[1] != 0)
    Check("nobody flies: not into a taken copilot seat", !b4.SitAsCopilot(b4.Seats[1] == 2 ? 3u : 2u, _ => true));
var n4 = new Crew(1, new[] { false, true, true }, new TurretKind[0], 1);
n4.Request(2); n4.Approve(2, _ => true, _ => true); n4.Request(3); n4.Approve(3, _ => true, _ => true);
n4.Remove(2);
Check("nobody flies: only then, the pilot's still there", n4.SeatOf(3) == 2 && !n4.SitAsCopilot(3, _ => true));
n4.LosePilot();
Check("nobody flies: not by someone who isn't aboard", !n4.SitAsCopilot(2, _ => true));
Check("nobody flies: whoever takes the copilot seat is the pilot", n4.SitAsCopilot(3, _ => true) && n4.Successor == 3 && n4.TakeOver()
    && n4.Pilot == 3 && !n4.Adrift && !n4.CrewMembers.Any());
Check("lost pilot: crew can still leave", b4.Remove(2) && b4.Remove(3) && !b4.CrewMembers.Any());

var dr = new Crew(1, new[] { false, true, false }, Fitted(1), 1);
dr.Request(2); dr.Approve(2, _ => true, _ => true); dr.Request(3); dr.Approve(3, _ => true, _ => true);
Check("drones: the list changes once", dr.SetDrones(new uint[] { 0, 0 }, new uint[0]) && !dr.SetDrones(new uint[] { 0, 0 }, new uint[0]));
Check("drones: not the pilot, not a stranger", !dr.Ride(1, 0) && !dr.Ride(9, 0) && !dr.Ride(2, 5));
dr.SetPermission(CrewSystem.FlightControl, 2);
Check("drones: not with the controls", !dr.Ride(2, 0) && dr.Ride(3, 0));
dr.SetPermission(CrewSystem.FlightControl, Crew.PilotOnly); dr.SetPermission(CrewSystem.Radar, Crew.AnyoneInSeat);
Check("drones: one each, nobody else's", !dr.Ride(3, 1) && !dr.Ride(2, 0) && dr.Controls(2, CrewSystem.Radar) && dr.Ride(2, 1));
Check("drones: away runs nothing but keeps the seat", !dr.Controls(2, CrewSystem.Radar) && dr.SeatOf(2) == 1 && dr.IsAway(2) && dr.MountOf(2) == 1);
dr.Launch(1, 50, 2);
Check("drones: theirs from the drop", dr.DronePilot(50) == 2 && dr.DroneOf(2) == 50 && dr.MountOf(2) < 0 && dr.IsAway(2) && dr.Loaded[1] == Crew.Gone);
Check("drones: keeps it when the list is made again", !dr.SetDrones(new uint[] { 3, Crew.Gone }, new uint[] { 50 }) && dr.DronePilot(50) == 2);
Check("drones: back, and again", dr.Return(2) && !dr.Return(2) && dr.DronePilot(50) == 0 && dr.Controls(2, CrewSystem.Radar) && dr.FlyDrone(2, 50));
Check("drones: shot down", dr.SetDrones(new uint[] { 3, Crew.Gone }, new uint[0]) && !dr.IsAway(2) && dr.DroneOf(2) == 0);
Check("drones: leaving the crew frees it", dr.Remove(3) && dr.Loaded[0] == 0);
dr.DronesOff = true;
Check("drones: the pilot turned it off", !dr.Ride(2, 0));
dr.DronesOff = false; dr.Ride(2, 0);
Check("drones: everyone back", dr.ReturnAll() && !dr.ReturnAll() && !dr.IsAway(2) && dr.Loaded[1] == Crew.Gone);
dr.Ride(2, 0);
Check("drones: the copilot takes over from one", dr.Successor == 2 && dr.TakeOver() && dr.Pilot == 2 && !dr.IsAway(2));

foreach (bool own in new[] { true, false })
foreach (bool crew in new[] { true, false })
foreach (bool eject in new[] { true, false })
{
    string on = $"options own {own}, crew {crew}, eject {eject}: ";
    bool Body(bool taken, bool inside, bool mine, bool camera, bool head) => ViewRules.ShowBody(taken, inside, mine, camera, head, own, crew);
    Check(on + "own body from the seat", Body(true, true, true, false, true) == own);
    Check(on + "own body through a turret camera", Body(true, true, true, true, true) == own);
    Check(on + "own body without a head bone stays hidden in the seat", !Body(true, true, true, false, false));
    Check(on + "others from the seat and the turret camera", Body(true, true, false, false, true) == crew && Body(true, true, false, true, true) == crew);
    Check(on + "others don't need a head bone", Body(true, true, false, false, false) == crew);
    Check(on + "everyone shows from outside", Body(true, false, true, false, true) && Body(true, false, false, false, false));
    Check(on + "an empty seat is always empty", !Body(false, true, true, false, true) && !Body(false, true, false, false, true) && !Body(false, false, false, false, true));
    Check(on + "view after leaving", ViewRules.StaysFirstPerson(eject, true) == eject && !ViewRules.StaysFirstPerson(eject, false));
}

Check("sequence: the next one is new", !Sequence.IsOld(6, 5, 0.05f, 0.5f));
Check("sequence: late and repeated ones are old", Sequence.IsOld(4, 5, 0.05f, 0.5f) && Sequence.IsOld(5, 5, 0.05f, 0.5f));
Check("sequence: around the end", !Sequence.IsOld(0, 255, 0.05f, 0.5f) && !Sequence.IsOld(2, 254, 0.05f, 0.5f) && Sequence.IsOld(255, 0, 0.05f, 0.5f));
Check("sequence: anything is new after a silence", !Sequence.IsOld(4, 5, 0.5f, 0.5f) && !Sequence.IsOld(200, 5, 9f, 0.5f));

var gt = new GunTrigger(0.5f);
Check("trigger: nothing before it's pulled", !gt.IsHeld(0f) && !gt.UntilShot(0f) && !gt.Owes(0f) && !gt.Once(0f));
gt.Press(true, 0, 1f);
Check("trigger: held", gt.IsHeld(1.2f) && gt.UntilShot(1.2f) && !gt.Owes(1.2f));
Check("trigger: counts as released without news", !gt.IsHeld(1.6f) && !gt.UntilShot(1.6f));
gt.Press(false, 0, 2f); gt.Press(true, 0, 3f); gt.Press(false, 0, 3f);
Check("trigger: a tap that arrives at once still makes one shot", !gt.IsHeld(3f) && gt.UntilShot(3f));
gt.Shot();
Check("trigger: and only one", !gt.UntilShot(3.1f));
gt.Press(true, 0, 4f); gt.Press(false, 0, 4f);
Check("trigger: a tap doesn't wait for ever", !gt.UntilShot(4.6f));
gt = new GunTrigger(0.5f); gt.Press(true, 0, 5f); gt.Press(false, 0, 5f);
Check("trigger: once", gt.Once(5f) && !gt.Once(5f));
gt = new GunTrigger(0.5f); gt.Press(false, 1, 6f);
Check("trigger: a tap that got lost is made up for by the shot count", gt.UntilShot(6f) && gt.Owes(6f));
gt = new GunTrigger(0.5f); gt.Press(false, 1, 6f);
Check("trigger: and launches a missile once", gt.Once(6f) && !gt.Once(6f));
gt = new GunTrigger(0.5f); gt.Press(true, 1, 6.5f); gt.Once(6.5f); gt.Press(false, 0, 6.6f);
Check("trigger: a tap that arrived isn't made up for again", !gt.Once(6.6f));
gt = new GunTrigger(0.5f); gt.Press(true, 2, 7f);
gt.Shot(); bool second = gt.Owes(7.1f); gt.Shot();
Check("trigger: slow guns fire as often as the gunner's did", second && !gt.Owes(7.1f) && gt.IsHeld(7.1f));
gt.Press(true, 1, 8f);
Check("trigger: shots that couldn't be fired are dropped", gt.Owes(8.4f) && !gt.Owes(8.6f));
gt.Press(true, 1, 9f); gt.Shot();
Check("trigger: and don't come back later", !gt.Owes(9.1f));
Check("shots: what came on top, also around the end", GunTrigger.NewShots(2, 5, 2, 5) == 0 && GunTrigger.NewShots(2, 7, 2, 5) == 2 && GunTrigger.NewShots(2, 1, 2, 255) == 2);
Check("shots: the old weapon's never fire the new one", GunTrigger.NewShots(3, 6, 2, 5) == 0 && GunTrigger.NewShots(3, 0, 2, 200) == 0);
gt = new GunTrigger(0.5f); gt.Press(true, 0, 10f); gt.Shot(); gt.Press(false, 3, 10.1f);
Check("trigger: letting go doesn't make a fast gun fire again", !gt.UntilShot(10.1f));

// Copilot 2 and WSO 3 in a three-seater that remembers: gun to the copilot, bomb to the WSO, jammer to anyone.
Crew Rearmed(uint copilot, uint wso, params string[] fitted) => RearmedBy(1, copilot, wso, fitted);
Crew RearmedBy(uint pilot, uint copilot, uint wso, string[] fitted)
{
    var seats = new uint[] { pilot, copilot, wso };
    return new Crew(9, new[] { true, true, true }, seats, new uint[0], new uint[fitted.Length], new uint[3], 2, new uint[0], new uint[0], new (uint, CrewSystem)[0]) { Fitted = fitted };
}
var due = new SeatMemory(""); due.Set("gun", 1); due.Set("bomb", 2); due.Set("Jamming", SeatMemory.Anyone);
List<(CrewSystem System, uint To)> Due(Crew? before, Crew now) => due.Due(before, now, Enumerable.Range(1, now.Fitted.Length - 1).Select(i => (CrewSystem)i).Where(s => now.NameOf(s).Length > 0));
Crew bare = Rearmed(2, 3, "FlightControl", "", "", "", "gun"), armed = Rearmed(2, 3, "FlightControl", "", "", "Jamming", "gun", "bomb");
Check("rearm: the new weapon goes to the seat that had it", Due(bare, armed).SequenceEqual(new[] { (Crew.Weapon(1), Crew.InSeat(2)) }));
Check("rearm: what was there already stays as it is", Due(armed, armed).Count == 0 && Due(armed, bare).Count == 0);
Check("rearm: not with nobody in that seat", Due(Rearmed(2, 0, "FlightControl", "", "", ""), Rearmed(2, 0, "FlightControl", "", "", "", "bomb")).Count == 0);
Check("memory: whoever takes a seat gets what it had", Due(Rearmed(2, 0, armed.Fitted), armed).SequenceEqual(new[] { (Crew.Weapon(1), Crew.InSeat(2)) }));
Check("rearm: a takeover isn't one", Due(Rearmed(2, 3), RearmedBy(2, 0, 3, armed.Fitted)).Count == 0);
Check("names: the second of a kind has a number", Rearmed(2, 3, "", "", "", "", "gun", "gun").NameOf(Crew.Weapon(1)) == "gun #2");

bool Close((float Yaw, float Pitch) at, float yaw, float pitch) => Math.Abs(at.Yaw - yaw) < 0.2f && Math.Abs(at.Pitch - pitch) < 0.2f;
LensLimits globe = LensLimits.Ahead(180f, 89f, -14f, -14f, -14f, -14f, -15f, -13f, 0f, 29f, 51f, 61f, 66f);
Check("globe: looks where it's clear", Close(globe.Nearest(60f, 30f), 60f, 30f) && Close(globe.Nearest(180f, 80f), 180f, 80f));
Check("globe: panning level stops at the edge, both sides", Close(globe.Nearest(95f, 0f), 90f, 0f) && Close(globe.Nearest(-95f, 0f), -90f, 0f));
Check("globe: looking up stops at the hull", Close(globe.Nearest(0f, -40f), 0f, -14f) && Close(globe.Nearest(180f, 60f), 180f, 66f));
Check("globe: no further down than straight down", Close(globe.Nearest(10f, 100f), 10f, 89f));
LensLimits window = LensLimits.Ahead(45f, 45f, -7f, -12f, -17f, -21f);
Check("window: 45 each way", Close(window.Nearest(70f, 60f), 45f, 45f) && Close(window.Nearest(-70f, 0f), -45f, 0f));
Check("window: up to the hull", Close(window.Nearest(0f, -30f), 0f, -7f) && Close(window.Nearest(180f, -40f), 45f, -21f));
Check("window: angles past a full turn", Close(window.Nearest(350f, 0f), -10f, 0f));
LensLimits rightSide = LensLimits.Right(89f, 33f, 61f, 71f, 75f, 77f, 78f, 78f, 77f, 75f, 71f, 58f, 24f, -55f,
    -60f, -60f, -60f, -60f, -60f, -60f, -60f, -60f, -60f, -60f, 33f, 61f), leftSide = rightSide.Mirrored();
Check("side globe: ahead and back, not through the hull", rightSide.Allows(0f, 0f) && rightSide.Allows(150f, 0f) && !rightSide.Allows(-90f, 0f) && !rightSide.Allows(-30f, 0f));
Check("side globe: the other one is its mirror", leftSide.Allows(0f, 0f) && leftSide.Allows(-150f, 0f) && !leftSide.Allows(90f, 0f));
Check("side globe: turns back the short way", leftSide.Nearest(20f, 0f) is (float ly, _) && ly < 11f && ly > 9f && rightSide.Nearest(-20f, 0f) is (float ry, _) && ry > -11f && ry < -9f);
bool inLimits = true, steady = true;
foreach (LensLimits limits in new[] { globe, window, rightSide, leftSide })
{
    for (float yaw = -200f; yaw <= 200f; yaw += 7f)
    {
        for (float pitch = -89f; pitch <= 89f; pitch += 5f)
        {
            (float y, float p) = limits.Nearest(yaw, pitch);
            inLimits &= limits.Allows(y, p + 0.01f) || limits.Allows(y, p - 0.01f) || limits.Allows(y, p);
            (float y2, float p2) = limits.Nearest(y, p);
            steady &= Math.Abs(y2 - y) < 0.3f && Math.Abs(p2 - p) < 0.3f;
        }
    }
}
Check("lens: always ends up inside the limits", inLimits);
Check("lens: and stays there", steady);

// AI crew: the pilot hands their aircraft to the AI and moves to the copilot seat
var ac = new Crew(80, new[] { false, true, true }, new TurretKind[0], 1);
Check("ai: needs a whole copilot seat", !ac.PilotToCopilot(s => s != 1, any) && ac.Pilot == 1 && !ac.AiPilot);
ac.Request(4);
Check("ai: pilot moves to the copilot seat", ac.PilotToCopilot(any, any) && ac.Pilot == 0 && ac.SeatOf(1) == 1 && ac.AiPilot && ac.AiOwner == 1);
Check("ai: whoever was waiting is dropped", ac.Pending.Count == 0);
Check("ai: not twice", !ac.PilotToCopilot(any, any));
Check("ai: everything is the AI's", !ac.CrewControls(CM) && !ac.CrewControls(Fly));
Check("ai: joins without asking", ac.Board(3, any, any) && ac.SeatOf(3) == 2 && ac.Pending.Count == 0);
Check("ai: not twice aboard", !ac.Board(3, any, any) && !ac.Board(0, any, any));
Check("ai: crew take a free system", ac.Take(3, CM) && ac.Controls(3, CM));
Check("ai: not one someone has", !ac.Take(1, CM) && ac.Controls(3, CM));
Check("ai: copilot takes the stick", ac.Take(1, Fly) && ac.Controls(1, Fly));
Check("ai: only the copilot flies", !ac.Take(3, Fly));
Check("ai: give back", ac.Release(1, Fly) && !ac.CrewControls(Fly) && !ac.Release(1, Fly));
Check("ai: not someone else's", !ac.Release(1, CM) && ac.Controls(3, CM));
Check("ai: copilot takes over when the AI is lost", ac.Successor == 1 && ac.TakeOver() && ac.Pilot == 1 && !ac.AiPilot && ac.AiOwner == 0);
Check("ai: nothing to take with a player flying", !ac.Take(3, Jam) && !ac.Board(5, any, any));
var full = new Crew(81, new[] { false, true }, new TurretKind[0], 1);
full.Request(2);
full.Approve(2, any, any);
Check("ai: copilot seat taken", !full.PilotToCopilot(any, any) && full.Pilot == 1 && full.SeatOf(2) == 1);
var lost = new Crew(82, new[] { false, true }, new TurretKind[0], 1);
lost.PilotToCopilot(any, any);
lost.LosePilot();
Check("ai: nobody flying is not the AI", lost.Adrift && !lost.AiPilot && !lost.Take(1, CM));
// Everyone got out and it's boarded again: a new crew, with the owner the host still knows
var again = new Crew(84, new[] { false, true, true }, new TurretKind[0], 0) { AiPilot = true, AiOwner = 1 };
Check("ai: boarded again, someone else first", again.Board(3, any, any) && again.SeatOf(3) == 1 && again.AiOwner == 1);
Check("ai: and the owner after them is still the owner", again.Board(1, any, any) && again.SeatOf(1) == 2 && again.AiOwner == 1);
// Who decides for the crew: the pilot, and with the AI flying the player who handed it over, while aboard
var led = new Crew(85, new[] { false, true, true }, new TurretKind[0], 1);
led.Request(2);
led.Approve(2, any, any);
Check("leads: the pilot", led.Leader == 1 && led.Leads(1) && !led.Leads(2) && !led.Leads(0) && !led.HandedOverBy(1));
led.Remove(2);
led.PilotToCopilot(any, any);
led.Board(2, any, any);
Check("leads: whoever handed it to the AI", led.Leader == 1 && led.Leads(1) && led.HandedOverBy(1) && !led.Leads(2) && !led.HandedOverBy(2) && !led.Leads(0));
var away = new Crew(86, new[] { false, true, true }, new TurretKind[0], 0) { AiPilot = true, AiOwner = 1 };
away.Board(3, any, any);
Check("leads: nobody while they aren't aboard", away.Leader == 0 && !away.Leads(1) && !away.Leads(3) && away.HandedOverBy(1));
away.Board(1, any, any);
Check("leads: again once they board", away.Leader == 1 && away.Leads(1));
var nobodys = new Crew(87, new[] { false, true }, new TurretKind[0], 0) { AiPilot = true };
nobodys.Board(3, any, any);
Check("leads: nobody in an aircraft that was the AI's", nobodys.Leader == 0 && !nobodys.Leads(3) && !nobodys.HandedOverBy(3) && !nobodys.HandedOverBy(0));
led.TakeOver();
Check("leads: the pilot again after a takeover", led.Leader == 1 && led.Leads(1) && !led.HandedOverBy(1));
var drifting = new Crew(88, new[] { false, true }, new TurretKind[0], 1);
drifting.LosePilot();
Check("leads: nobody with nobody flying", drifting.Leader == 0 && !drifting.Leads(1));

var al = new Crew(83, new[] { false, true }, new TurretKind[0], 1);
al.SetWeapons(new[] { "bomb", "bomb" });
al.PilotToCopilot(any, any);
al.ShareLaser(2, new uint[] { 0, 1 }, _ => true);
Check("ai laser: the AI has the spots", al.HoldsGuided(0) && al.Laser.Of(0) == 2);
al.Take(1, Crew.Weapon(0));
al.ShareLaser(2, new uint[] { 0, 1 }, _ => true);
Check("ai laser: shared with crew holding a guided weapon", al.HoldsGuided(1) && al.HoldsGuided(0) && al.Laser.Of(0) == 1 && al.Laser.Of(1) == 1);

Func<uint, (int, bool)> AiUse(int ai, int copilot) => id => id == 0 ? (ai, true) : (copilot, true);
Check("ai laser: its idle spot goes to the copilot", al.ShareLaser(2, new uint[] { 0, 1 }, _ => true, AiUse(0, 2)) && al.Laser.Of(1) == 2 && al.Laser.Borrowed(1) == 1 && al.Laser.Lent(0) == 1);
Check("ai laser: and the copilot's to the AI", al.ShareLaser(2, new uint[] { 0, 1 }, _ => true, AiUse(2, 0)) && al.Laser.Of(0) == 2 && al.Laser.Borrowed(0) == 1 && al.Laser.Lent(1) == 1);

// The AI flying for a player is a shooter of its own, CrewScore.AiShooter, so its part can be told from the owner's.
const uint aiId = uint.MaxValue;
var aks = new KillShares();
aks.Add(60, new uint[] { aiId }, 40f);
aks.Add(60, new uint[] { 0 }, 25f);
aks.Add(60, new uint[] { aiId, 2 }, 10f);
Check("ai score: the AI's damage is listed as its own", aks.Gunners(60)[aiId] == 45f && aks.Gunners(60)[2] == 5f);
Check("ai score: what the owner did as pilot stays the pilot's", !aks.Gunners(60).ContainsKey(0) && aks.Gunners(60).Count == 2);
var aiGun = new Shooters();
aiGun.Fired(0, 1f);
aiGun.Fired(aiId, 9f);
Check("ai score: a hit after the hand-over is the AI's, not the pilot's from before", Shooters.Current(new[] { aiGun })!.SequenceEqual(new uint[] { aiId }));

// Who may drop a Hammerhead with the AI flying
var dd = new Crew(90, new[] { false, true, true }, new TurretKind[0], 1);
dd.SetDrones(new uint[] { 0, 0 }, new uint[0]);
Check("drop: not with a player flying", !dd.CanDropDrone(1));
dd.PilotToCopilot(any, any);
dd.Board(3, any, any);
Check("drop: from a seat with the AI flying, not a stranger", dd.CanDropDrone(1) && dd.CanDropDrone(3) && !dd.CanDropDrone(9));
dd.Ride(3, 0);
Check("drop: from inside a loaded one", dd.MountOf(3) == 0 && dd.CanDropDrone(3));
dd.Launch(0, 60, 3);
Check("drop: not while flying one that was dropped", dd.DroneOf(3) == 60 && !dd.CanDropDrone(3) && dd.CanDropDrone(1));

// Who flies it: one answer from the crew's flags, through every change of pilot (T9)
string Who(Crew c) => c.Adrift ? "nobody" : c.AiPilot ? "ai" : c.Pilot != 0 ? "player" : "nobody yet";
var fl = new Crew(91, new[] { false, true, true }, new TurretKind[0], 1);
Check("flown: by its pilot", Who(fl) == "player" && fl.FlownBy == Flown.Player);
fl.PilotToCopilot(any, any);
Check("flown: by the AI after the hand-over, with no pilot", Who(fl) == "ai" && fl.FlownBy == Flown.Ai && fl.Pilot == 0);
fl.LosePilot();
Check("flown: by nobody once the pilot is lost", Who(fl) == "nobody" && fl.FlownBy == Flown.Nobody && !fl.AiPilot);
var fl2 = new Crew(92, new[] { false, true, true }, new TurretKind[0], 1);
fl2.Request(2); fl2.Approve(2, any, any);
Check("flown: the copilot flies on as the pilot", fl2.TakeOver() && Who(fl2) == "player" && fl2.FlownBy == Flown.Player && fl2.Pilot == 2);
var fl3 = new Crew(93, new[] { false, true, true }, new TurretKind[0], 0);
Check("flown: by nobody yet, in a crew made for an aircraft without a player", Who(fl3) == "nobody yet" && fl3.FlownBy == Flown.NobodyYet);

// The gate for what someone in a crew may ask at all (T8), as the host's request handler had it before it was split
var actions = (CrewAction[])Enum.GetValues(typeof(CrewAction));
var gate = new Crew(94, new[] { false, true, true }, new TurretKind[0], 1);
gate.Request(2); gate.Approve(2, any, any); gate.Request(3); gate.Approve(3, any, any);
gate.SetDrones(new uint[] { 0, 0 }, new uint[0]);
Check("gate: in a seat, everything goes on to its own rules", actions.All(a => gate.MayAsk(2, a) == Asked.Yes && gate.MayAsk(1, a) == Asked.Yes));
gate.Ride(3, 0);
var fromDrone = new[] { CrewAction.LeaveDrone, CrewAction.DropDrone, CrewAction.SetDrones };
Check("gate: away in a Hammerhead, only coming back, dropping and its switch", gate.IsAway(3)
    && actions.All(a => gate.MayAsk(3, a) == (fromDrone.Contains(a) ? Asked.Yes : Asked.No)));
Check("gate: away, not even leaving the aircraft", gate.MayAsk(3, CrewAction.Leave) == Asked.No && gate.MayAsk(3, CrewAction.Eject) == Asked.No);
gate.LosePilot();
var out_ = new[] { CrewAction.Leave, CrewAction.Eject, CrewAction.LeaveDrone };
Check("gate: with nobody flying, only getting out, and the next seat key for the copilot seat", gate.Adrift
    && actions.All(a => gate.MayAsk(2, a) == (out_.Contains(a) ? Asked.Yes : a == CrewAction.Next ? Asked.CopilotSeatAdrift : Asked.No)));
Check("gate: with nobody flying and away, only coming back", gate.IsAway(3)
    && actions.All(a => gate.MayAsk(3, a) == (a == CrewAction.LeaveDrone ? Asked.Yes : a == CrewAction.Next ? Asked.CopilotSeatAdrift : Asked.No)));

// Marks for something under way right now (T12)
var mk = new Mark();
using (mk.Begin())
{
    using (mk.Begin()) { }
    Check("mark: still on after one inside it ended", mk.On);
}
Check("mark: off again at the end", !mk.On);
try { using (mk.Begin()) throw new InvalidOperationException(); } catch (InvalidOperationException) { }
Check("mark: off again after a failure", !mk.On);
var mv = new Mark<string?>();
using (mv.Begin("a"))
using (mv.Begin(null))
    Check("mark: holds what it was last given", mv.Value == null);
Check("mark: nothing marked afterwards", mv.Value == null);
default(Mark.Scope).Dispose();
Check("mark: a scope never begun changes nothing", !mk.On);

// Which PC fires what a crew member triggers, and how it reads the trigger (T14), against the rule as it was spelled out
foreach (Fires what in new[] { Fires.Other, Fires.PlainGuns, Fires.HostLaunched })
{
    bool same = true, sameRead = true;
    for (int bits = 0; bits < 8; bits++)
    {
        bool sim = (bits & 1) != 0, host = (bits & 2) != 0, me = (bits & 4) != 0;
        bool before = what == Fires.HostLaunched ? host : sim || ((host || me) && what == Fires.PlainGuns);
        same &= FiringRule.FiresHere(what, sim, host, me) == before;
        bool slow = sim;
        TriggerRead readBefore = what != Fires.PlainGuns ? TriggerRead.Once : me ? TriggerRead.Held : slow ? TriggerRead.Owed : TriggerRead.UntilShot;
        sameRead &= FiringRule.Read(what, me, slow) == readBefore;
    }
    Check($"firing: {what} fires on the same PCs as before", same);
    Check($"firing: {what} reads the trigger as before", sameRead);
}
Check("firing: a crew member's missile is launched by the host only, not by the pilot's PC",
    FiringRule.FiresHere(Fires.HostLaunched, false, true, false) && !FiringRule.FiresHere(Fires.HostLaunched, true, false, true));
Check("firing: a plain gun fires on the pilot's PC, the host and the shooter's, and nowhere else",
    FiringRule.FiresHere(Fires.PlainGuns, true, false, false) && FiringRule.FiresHere(Fires.PlainGuns, false, true, false)
    && FiringRule.FiresHere(Fires.PlainGuns, false, false, true) && !FiringRule.FiresHere(Fires.PlainGuns, false, false, false));
Check("firing: guided shells only on the pilot's PC", FiringRule.FiresHere(Fires.Other, true, false, false) && !FiringRule.FiresHere(Fires.Other, false, true, true));

// The copilot's stick on the PC that simulates the aircraft (T14)
var sc = new Crew(95, new[] { true, true, true }, new TurretKind[0], 1);
sc.Request(2); sc.Approve(2, any, any);
sc.SetPermission(CrewSystem.FlightControl, 2);
var hs = new HeardStick();
StickNow quiet = hs.Now(10f, 1f, sc);
Check("stick: nothing heard centres it and leaves throttle and axis", quiet.Pitch == 0f && quiet.Roll == 0f && quiet.Yaw == 0f && quiet.Brake == 0f && quiet.Throttle == null && quiet.Axis == null);
hs.Take(new CrewStick { Player = 2, Sequence = 5, Pitch = 0.5f, Roll = -0.25f, Yaw = 0.1f, Brake = 1f, Throttle = 0.7f, Axis = 0.3f }, 10f, 1f);
StickNow got = hs.Now(10.5f, 1f, sc);
Check("stick: heard, it is theirs", got.Pitch == 0.5f && got.Roll == -0.25f && got.Yaw == 0.1f && got.Brake == 1f);
Check("stick: throttle and axis stay until they move theirs", got.Throttle == null && got.Axis == null);
hs.Take(new CrewStick { Player = 2, Sequence = 6, Throttle = 0.7f, Axis = 0.3f, ThrottleUsed = true, AxisMoved = true }, 10.1f, 1f);
got = hs.Now(10.5f, 1f, sc);
Check("stick: then theirs", got.Throttle == 0.7f && got.Axis == 0.3f);
hs.Take(new CrewStick { Player = 2, Sequence = 4, Pitch = 1f }, 10.2f, 1f);
Check("stick: one that arrives late is left out", hs.Now(10.5f, 1f, sc).Pitch == 0f && hs.Now(10.5f, 1f, sc).Throttle == 0.7f);
Check("stick: blacked out, it centres", hs.Now(10.5f, 1f, sc, false).Throttle == null && hs.Now(10.5f, 1f, sc, false).Brake == 0f);
Check("stick: too old, it centres", hs.Now(11.1f, 1f, sc).Throttle == null);
Check("stick: counts right up to the timeout", hs.Now(11.05f, 1f, sc).Throttle == 0.7f);
sc.SetPermission(CrewSystem.FlightControl, Crew.PilotOnly);
Check("stick: not from someone who no longer has the controls", hs.Now(10.5f, 1f, sc).Throttle == null);
Check("stick: not without a crew", hs.Now(10.5f, 1f, null).Throttle == null);
sc.SetPermission(CrewSystem.FlightControl, 2);
hs.Forget();
Check("stick: forgotten", hs.Now(10.5f, 1f, sc).Throttle == null);

// Crew's parts of a kill, worked out in one place (T15)
var kp = new KillShares();
kp.Add(10, new uint[] { 2 }, 30f);
kp.Add(10, new uint[] { 2, 3 }, 20f);
kp.Add(11, new uint[] { 4 }, 0.5f);
kp.Add(12, new uint[] { 5 }, 40f);
var dealt = new Dictionary<uint, float> { [10] = 100f, [11] = 0.5f, [12] = 99.5f };
var kparts = kp.Parts(dealt, id => id != 12);
Check("kill parts: a gunner's damage over all damage to the target", kparts.Count == 2
    && kparts.Any(p => p.Dealer == 10 && p.Gunner == 2 && Math.Abs(p.Part - 0.2f) < 1e-6f)
    && kparts.Any(p => p.Dealer == 10 && p.Gunner == 3 && Math.Abs(p.Part - 0.05f) < 1e-6f));
Check("kill parts: an aircraft under 1 percent isn't split", !kparts.Any(p => p.Dealer == 11));
Check("kill parts: only the aircraft being paid for", !kparts.Any(p => p.Dealer == 12) && kp.Parts(dealt, id => id == 12).Single().Gunner == 5);
Check("kill parts: nothing without gunners", new KillShares().Parts(dealt, id => true).Count == 0);

// The penalty for shooting down a teammate: which aircraft the game blames, and each gunner's part of it
var blame = new KillShares();
blame.Add(10, new uint[] { 2 }, 30f);
blame.Add(10, new uint[] { 2, 3 }, 20f);
blame.Add(10, new uint[] { uint.MaxValue }, 10f);
var owes = blame.PartsOf(10, 100f);
Check("penalty: a gunner's damage over that aircraft's", owes.Count == 3 && Math.Abs(owes.Single(p => p.Gunner == 2).Part - 0.4f) < 1e-6f
    && Math.Abs(owes.Single(p => p.Gunner == 3).Part - 0.1f) < 1e-6f);
Check("penalty: the AI's own part is kept apart, and the rest is nobody's", Math.Abs(owes.Single(p => p.Gunner == uint.MaxValue).Part - 0.1f) < 1e-6f
    && Math.Abs(owes.Sum(p => p.Part) - 0.6f) < 1e-6f);
Check("penalty: nobody aboard fired", blame.PartsOf(11, 50f).Count == 0);
KeyValuePair<uint, float> Did(uint id, float damage) => new KeyValuePair<uint, float>(id, damage);
Check("penalty: the most damage is blamed", KillShares.Blamed(new[] { Did(10, 5f), Did(11, 80f), Did(12, 15f) }, id => true) == 11);
Check("penalty: on equal damage the later one", KillShares.Blamed(new[] { Did(10, 50f), Did(11, 50f) }, id => true) == 11);
Check("penalty: not one the match doesn't know", KillShares.Blamed(new[] { Did(10, 80f), Did(11, 20f) }, id => id != 10) == 11);
Check("penalty: hardly any damage blames nobody", KillShares.Blamed(new[] { Did(10, 1f) }, id => true) == null);
Check("penalty: no damage blames nobody", KillShares.Blamed(new KeyValuePair<uint, float>[0], id => true) == null);

// What a hand-over is, from the host's message (T11), against the conditions as the routine spelled them
foreach (PilotLost why in new[] { PilotLost.Killed, PilotLost.Ejected, PilotLost.Disconnected, PilotLost.Drone, PilotLost.Ai })
    foreach (uint to in new uint[] { 0, 7 })
    {
        Handing handed = HandOverRule.Of(why, to);
        bool drone = why == PilotLost.Drone, toAi = why == PilotLost.Ai && to == 0;
        int steps = to == 0 || why == PilotLost.Drone ? 2 : 1;
        Check($"hand-over: {why} to {(to == 0 ? "nobody" : "a player")} is {handed}", HandOverRule.IsDrone(handed) == drone && (handed == Handing.ToAi) == toAi
            && HandOverRule.Steps(handed) == steps && (handed == Handing.ToCrew) == (to != 0 && !drone) && (handed == Handing.ToNobody) == (to == 0 && !drone && !toAi)
            && (handed == Handing.DroneToCrew) == (drone && to != 0));
    }
// Where a dropped load lands. The numbers are the game's own (build 7890779edb9c): the parachutes from its prefabs, the air from its curve
{
    const float step = 1f / 60f;
    float Curve((float At, float Value, float Slope)[] keys, float x)
    {
        for (int i = 1; i < keys.Length; i++)
            if (x <= keys[i].At)
            {
                var (a, b) = (keys[i - 1], keys[i]);
                float d = b.At - a.At, u = Math.Max((x - a.At) / d, 0f), u2 = u * u, u3 = u2 * u;
                return (2 * u3 - 3 * u2 + 1) * a.Value + (u3 - 2 * u2 + u) * d * a.Slope + (3 * u2 - 2 * u3) * b.Value + (u3 - u2) * d * b.Slope;
            }
        return keys[^1].Value;
    }
    var air = new[] { (0f, 1.225f, -0.0982f), (9.9828f, 0.4031f, -0.0589f), (14.9962f, 0.1922f, -0.032f), (19.9895f, 0.0833f, -0.0153f), (34.9897f, 0.0005f, 0f) };
    float Density(float height) => Curve(air, height * 0.001f);
    LoadChutes Chutes(int count, float mass, float spring, float slack, float rate, float shut, float slope0, float slope1) => new LoadChutes
    {
        Count = count, Delay = 1f, CanopyMass = 40f, Spring = spring, Slack = slack, OpenRate = rate, MaxDrag = mass / count,
        Drag = open => Curve(new[] { (0f, shut, slope0), (1f, 1f, slope1) }, open),
    };
    Func<Vector3, Vector3, Vector3?> Flat(float height) => (a, b) => b.Y <= height ? a + (b - a) * ((a.Y - height) / (a.Y - b.Y)) : null;

    // Every parachute on its own and pushing the others away, as CargoDeploymentSystem.FixedUpdate and Parachute have it
    (Vector3 Place, float Time) Each(Vector3 load, Vector3 velocity, float mass, LoadChutes c, Vector3 wind, float stiffness, float radius)
    {
        var random = new Random(1);
        int n = c.Count;
        var at = new Vector3[n]; var moving = new Vector3[n]; var open = new float[n];
        bool deployed = false;
        float time = 0f;
        while (load.Y > 0f && time < 600f)
        {
            Vector3 force = Vector3.Zero;
            if (time >= c.Delay)
            {
                for (int i = 0; i < n && !deployed; i++)
                    (moving[i], at[i]) = (velocity, load - Vector3.Normalize(velocity) * 2f + new Vector3((float)random.NextDouble(), 0f, (float)random.NextDouble()) * 0.5f);
                deployed = true;
                var push = new Vector3[n];
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++)
                        if (i != j && at[i] - at[j] is var apart && apart.Length() is var far && far > 0f && 4f * radius * (open[i] + open[j]) is var room && far < room)
                            push[i] += stiffness * (room - far) * Vector3.Normalize(apart);
                for (int i = 0; i < n; i++)
                {
                    Vector3 line = at[i] - load, along = Vector3.Normalize(line), through = moving[i] - wind;
                    float tension = Math.Max(line.Length() - c.Slack, 0f) * c.Spring;
                    Vector3 pull = -Vector3.UnitY * (40f * 9.81f) - along * tension - through * (c.MaxDrag * c.Drag(open[i]) * Density(load.Y)) + push[i];
                    open[i] = Math.Min(open[i] + Math.Min(through.Length() * 0.03f, c.OpenRate) * step, 1f);
                    force += along * Math.Min(tension, mass * 200f);
                    moving[i] += pull / 40f * step;
                    at[i] += moving[i] * step;
                    Vector3 lean = at[i] - load + (wind == Vector3.Zero ? wind : Vector3.Normalize(wind));
                    lean.Y = 0f;
                    at[i] += ((lean.Length() > 1e-4f ? Vector3.Normalize(lean) : Vector3.Zero) - Vector3.UnitY) * step;
                }
            }
            velocity += (force / mass - Vector3.UnitY * 9.81f) * step;
            load += velocity * step;
            time += step;
        }
        return (load, time);
    }

    var kinds = new (string Name, float Mass, LoadChutes Chutes, float Stiffness, float Radius)[]
    {
        ("6 parachutes, 6x6", 20000f, Chutes(6, 20000f, 2000f, 14f, 0.333f, 0.1f, 0.064f, 1.241f), 70000f, 2.2f),
        ("4 parachutes, LCV45", 10000f, Chutes(4, 10000f, 2000f, 14f, 0.333f, 0.05f, 0.085f, 2.235f), 70000f, 2f),
        ("3 parachutes, light truck", 5100f, Chutes(3, 5100f, 1500f, 14f, 0.333f, 0.1f, 0.085f, 0.012f), 100000f, 1.8f),
        ("1 parachute, pallet", 1500f, Chutes(1, 1500f, 2000f, 10f, 0.25f, 0.1f, 0.085f, 1.422f), 100000f, 1.8f),
    };
    var breeze = new Vector3(6f, 0f, 0f);
    foreach (var kind in kinds)
        foreach (float speed in new[] { 60f, 100f, 150f })
            foreach ((float height, float within) in new[] { (150f, 5f), (300f, 6f), (1000f, 25f) })
            {
                Vector3 from = new Vector3(0f, height, 0f), going = new Vector3(0f, 0f, speed - 13f);
                var alone = LoadFall.Land(from, going, kind.Mass, kind.Chutes, breeze, step, Density, Flat(0f));
                var each = Each(from, going, kind.Mass, kind.Chutes, breeze, kind.Stiffness, kind.Radius);
                Check($"load: {kind.Name} from {height} m at {speed} m/s lands as with every parachute followed ({(alone == null ? "never" : Vector3.Distance(alone.Value.Place, each.Place).ToString("0.0"))} m off)",
                    alone is var (place, time) && Vector3.Distance(place, each.Place) < within && Math.Abs(time - each.Time) < 0.6f);
            }

    // Drops recorded in the game (2026-12-24, 100 m/s, wind 6 m/s but the first): where the load was let go and how fast, and where it touched down
    LoadChutes container = Chutes(4, 8500f, 2000f, 14f, 0.333f, 0.05f, 0.085f, 2.235f), pallet = Chutes(1, 1500f, 2000f, 10f, 0.25f, 0.1f, 0.085f, 1.422f);
    container.Sets = pallet.Sets = 2;
    foreach (var (name, mass, chutes, drag, windy, from, going, down, inAir, within) in new (string, float, LoadChutes, float, bool, Vector3, Vector3, Vector3, float, float)[]
    {
        ("LCV45, no wind", 10000f, kinds[1].Chutes, 0f, false, new(-34536.1f, 313.7f, 35165.7f), new(61.749f, -0.164f, 61.821f), new(-34349.3f, 21.5f, 35352.7f), 26.8f, 8f),
        ("LCV45", 10000f, kinds[1].Chutes, 0f, true, new(-34528.9f, 316.4f, 35159.6f), new(62.288f, -0.088f, 61.375f), new(-34195.5f, 21.6f, 35345.1f), 27.1f, 8f),
        ("LCV45 from 1000 m", 10000f, kinds[1].Chutes, 0f, true, new(-35133.4f, 1014.1f, 34510.7f), new(63.767f, -0.119f, 58.368f), new(-34351.2f, 21.4f, 34690f), 100.1f, 9f),
        ("6x6 AT", 20000f, kinds[0].Chutes, 0f, true, new(-34591f, 298.5f, 35013.4f), new(64.172f, 2.198f, 58.431f), new(-34277.1f, 22f, 35169.7f), 26.3f, 5f),
        ("light truck", 5100f, kinds[2].Chutes, 0f, true, new(-34005.4f, 321f, 35682.2f), new(62.577f, 0.512f, 61.708f), new(-33690.3f, 21.1f, 35832.8f), 29f, 7f),
        ("munitions pallet", 1500f, pallet, 3f * 1.45f * 1.45f, true, new(-34182.7f, 318.5f, 35505.2f), new(63.41f, 0.688f, 62.61f), new(-33754.4f, 21.2f, 35613.2f), 51.3f, 5f),
        ("fuel container", 8500f, container, 3f * 2.58f * 2.58f, true, new(-34406f, 305.3f, 35184f), new(64.754f, 2.168f, 58.932f), new(-34006.4f, 32.2f, 35300.7f), 46.9f, 5f),
    })
    {
        var lands = LoadFall.Land(from, going, mass, chutes, windy ? breeze : Vector3.Zero, step, Density, Flat(down.Y), drag);
        Check($"load: {name} lands where it did in the game ({(lands == null ? "never" : Vector3.Distance(lands.Value.Place, down).ToString("0.0"))} m off)",
            lands is var (place, time) && Vector3.Distance(place, down) < within && Math.Abs(time - inAir) < 1f);
    }

    // The turn rate, read ten times a second from a velocity with up to 0.2 m/s of noise each way at 88 m/s
    {
        var random = new Random(1);
        float worst = 0f, ends = 0f;
        for (int i = 0; i < 300; i++)
        {
            var seen = new List<(float At, float Value)>();
            for (int j = 0; j <= 10; j++)
                seen.Add((100f + j * 0.1f, 0.06f * j * 0.1f + (float)(random.NextDouble() * 0.4 - 0.2) / 88f));
            worst = Math.Max(worst, Math.Abs(LoadFall.Slope(seen) - 0.06f));
            ends = Math.Max(ends, Math.Abs((seen[10].Value - seen[5].Value) / 0.5f - 0.06f));
        }
        Check($"load: a turn of 0.06 rad/s through noise, at worst {worst:0.0000} off ({ends:0.0000} from two values half a second apart)", worst < 0.004f && ends > worst * 2f);
    }

    var plain = LoadFall.Land(new Vector3(0f, 500f, 0f), new Vector3(0f, 0f, 80f), 59000f, null, breeze, step, Density, Flat(0f));
    float falls = MathF.Sqrt(2f * 500f / 9.81f);
    Check("load: without parachutes it falls freely, and the wind does nothing", plain is var (fell, took) && Math.Abs(took - falls) < 0.1f && Math.Abs(fell.Z - 80f * falls) < 8f && fell.X == 0f);
    var lcv = kinds[1];
    var calm = LoadFall.Land(new Vector3(0f, 300f, 0f), new Vector3(0f, 0f, 87f), lcv.Mass, lcv.Chutes, Vector3.Zero, step, Density, Flat(0f));
    Check("load: no wind, no drift", calm is var (still, _) && Math.Abs(still.X) < 0.01f);
    var hill = LoadFall.Land(new Vector3(0f, 300f, 0f), new Vector3(0f, 0f, 87f), lcv.Mass, lcv.Chutes, breeze, step, Density, Flat(200f));
    Check("load: lands on the hill, not under it", hill is var (top, _) && Math.Abs(top.Y - 200f) < 0.01f);
    Check("load: nothing below, no landing", LoadFall.Land(new Vector3(0f, 300f, 0f), Vector3.Zero, lcv.Mass, lcv.Chutes, breeze, step, Density, (_, _) => null) == null);
}
Console.WriteLine($"{run - failed}/{run} passed");
return failed == 0 ? 0 : 1;
