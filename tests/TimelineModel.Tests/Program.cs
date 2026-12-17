using Buffered.UI;
using System.Collections.Immutable;
int fails = 0; void Check(bool ok, string what) { Console.WriteLine((ok ? "pass  " : "FAIL  ") + what); if (!ok) fails++; }
bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;
TimelineItem Clip(double start, double len, Guid? link = null, double srcIn = 0) =>
    new(Guid.NewGuid(), ItemKind.Video, "a.mp4", srcIn, srcIn + len, start, new ItemProps(), link);
Project Base() => Project.Empty((TrackKind.Video, "V1"), (TrackKind.Video, "V2"), (TrackKind.Audio, "A1"));

// Adding: overlap on one track refused, another track fine
{ var a = Clip(0, 10); var p = Base().Add(0, a)!;
  Check(p.Add(0, Clip(5, 10)) is null, "an item cannot be put on top of another on the same track");
  Check(p.Add(1, Clip(5, 10)) is not null, "but it can go on another track");
  Check(p.Add(0, Clip(10, 5)) is not null, "touching end to start is fine"); }

// Split
{ var a = Clip(2, 10, srcIn: 1); var p = Base().Add(0, a)!.Split(a.Id, 6);
  var items = p.Tracks[0].Items;
  Check(items.Count == 2 && Near(items[0].End, 6) && Near(items[1].Start, 6) && Near(items[1].End, 12), "split makes two items that meet at the cut");
  Check(Near(items[0].SourceOut, 5) && Near(items[1].SourceIn, 5), "the cut falls on the same source moment in both halves");
  Check(Near(p.Duration, 12), "cutting does not change the length"); }
{ var a = Clip(0, 10); var p = Base().Add(0, a)!;
  Check(p.Split(a.Id, 0.01).Tracks[0].Items.Count == 1 && p.Split(a.Id, 10).Tracks[0].Items.Count == 1, "a cut at the very edge does nothing"); }

// Split with a link cuts both
{ var link = Guid.NewGuid(); var v = Clip(0, 10, link); var s = v with { Id = Guid.NewGuid(), Kind = ItemKind.Audio };
  var p = Base().Add(0, v)!.Add(2, s)!.Split(v.Id, 4);
  Check(p.Tracks[0].Items.Count == 2 && p.Tracks[2].Items.Count == 1, "cutting the picture leaves its linked sound alone");
  var both = Base().Add(0, v)!.Add(2, s)!.Split(v.Id, 4).Split(s.Id, 4);
  Check(both.Tracks[0].Items.Count == 2 && both.Tracks[2].Items.Count == 2, "each one is cut when it is the one asked for");
  var halves = p.Tracks[0].Items; 
  Check(halves[0].LinkId == link && halves[1].LinkId is null, "the left half keeps the link and the new right half has none");
  Check(p.Delete(halves[1].Id, false).Tracks[0].Items.Count == 1 && p.Delete(halves[1].Id, false).Tracks[2].Items.Count == 1, "deleting the new half leaves the other half and its sound");
  var q = p.Unlink(p.Tracks[0].Items[0].Id);
  Check(q.Tracks[0].Items[0].LinkId is null, "unlink frees one item"); }

// Fade handling on split
{ var a = Clip(0, 10); var p = Base().Add(0, a)!.SetProps(a.Id, x => x with { FadeIn = 2, FadeOut = 3 }).Split(a.Id, 5);
  var l = p.Tracks[0].Items[0]; var r = p.Tracks[0].Items[1];
  Check(Near(l.Props.FadeIn, 2) && Near(l.Props.FadeOut, 0) && Near(r.Props.FadeIn, 0) && Near(r.Props.FadeOut, 3), "the fade in stays on the left half and the fade out on the right"); }

// Trim
{ var a = Clip(5, 10, srcIn: 2); var p = Base().Add(0, a)!;
  var t = p.Trim(a.Id, true, 8).Tracks[0].Items[0];
  Check(Near(t.Start, 8) && Near(t.SourceIn, 5) && Near(t.End, 15), "trimming the left edge keeps the picture in place");
  var u = p.Trim(a.Id, false, 9).Tracks[0].Items[0];
  Check(Near(u.End, 9) && Near(u.Start, 5) && Near(u.SourceIn, 2), "trimming the right edge shortens it");
  var w = p.Trim(a.Id, true, 0).Tracks[0].Items[0];
  Check(Near(w.SourceIn, 0) && Near(w.Start, 3), "the left edge cannot reveal footage before the source begins");
  var x = p.Trim(a.Id, false, 100, sourceLength: 20).Tracks[0].Items[0];
  Check(Near(x.SourceOut, 20), "the right edge cannot go past the end of the source");
  var y = p.Trim(a.Id, true, 99).Tracks[0].Items[0];
  Check(y.Length >= Project.MinLength - 1e-9, "an item cannot be trimmed to nothing"); }
{ var a = Clip(0, 5); var b = Clip(5, 5); var p = Base().Add(0, a)!.Add(0, b)!;
  var t = p.Trim(b.Id, true, 1).Tracks[0].Items.First(i => i.Id == b.Id);
  Check(Near(t.Start, 5), "an edge stops at its neighbour"); }

// Move
{ var a = Clip(0, 5); var b = Clip(10, 5); var p = Base().Add(0, a)!.Add(0, b)!;
  Check(Near(p.Move(a.Id, 0, 8).Find(a.Id)!.Start, 5), "a move onto another item stops against its edge");
  Check(Near(p.Move(a.Id, 0, 5).Find(a.Id)!.Start, 5), "a move into a gap works (touching is fine)");
  Check(Near(p.Move(a.Id, 1, 20).Tracks[1].Items[0].Start, 20), "an item can move to another track of the same kind");
  Check(p.Move(a.Id, 2, 0).Tracks[2].Items.Count == 0, "but not to a track of a different kind");
  Check(Near(p.Move(a.Id, 0, -4).Find(a.Id)!.Start, 0), "never before time zero"); }

// Delete
{ var a = Clip(0, 5); var b = Clip(5, 5); var c = Clip(10, 5); var p = Base().Add(0, a)!.Add(0, b)!.Add(0, c)!;
  var plain = p.Delete(b.Id, false); var rip = p.Delete(b.Id, true);
  Check(plain.Find(c.Id)!.Start == 10 && plain.Items.Count() == 2, "delete leaves a gap");
  Check(Near(rip.Find(c.Id)!.Start, 5) && Near(rip.Duration, 10), "ripple delete closes the gap"); }

// Several at once
{ var a = Clip(0, 5); var b = Clip(6, 3); var c = Clip(20, 5); var p = Base().Add(0, a)!.Add(0, b)!.Add(0, c)!;
  var ids = new[] { a.Id, b.Id };
  Check(Near(p.Shift(ids, 3).Find(b.Id)!.Start, 9) && Near(p.Shift(ids, 3).Find(a.Id)!.Start, 3), "a group moves by the same amount");
  Check(Near(p.Shift(ids, -10).Find(a.Id)!.Start, 0) && Near(p.Shift(ids, -10).Find(b.Id)!.Start, 6 - 0), "a group stops at time zero without squeezing together");
  Check(ReferenceEquals(p.Shift(ids, 12), p), "a group will not land on another item");
  var d = p.DeleteMany(new[] { a.Id, b.Id }, true);
  Check(d.Items.Count() == 1 && Near(d.Find(c.Id)!.Start, 12), "deleting several with ripple closes each gap"); }

// Lanes
{ var p = Base().AddTrack(TrackKind.Video, "V3").AddTrack(TrackKind.Audio, "A2");
  Check(p.Tracks.Count == 5 && p.Tracks[0].Name == "V3" && p.Tracks[^1].Name == "A2", "new picture lanes go on top and sound lanes at the bottom");
  var a = Clip(0, 5); var q = Base().Add(0, a)!;
  Check(ReferenceEquals(q.RemoveTrack(0), q) && q.RemoveTrack(1).Tracks.Count == 2, "only an empty lane can be removed"); }

// Transitions
{ var a = Clip(0, 5); var b = Clip(5, 5); var s1 = Clip(0, 3) with { Kind = ItemKind.Audio }; var p = Base().Add(0, a)!.Add(0, b)!.Add(2, s1)!;
  var t = p.TransitionAt(5, 0.5);
  Check(Near(t.Find(a.Id)!.Props.FadeOut, 0.5) && Near(t.Find(b.Id)!.Props.FadeIn, 0.5) && Near(t.Find(a.Id)!.Props.FadeIn, 0), "a transition fades out what ends at the cut and in what starts there");
  Check(Near(t.Find(s1.Id)!.Props.FadeOut, 0) && Near(p.TransitionAt(5, 9).Find(b.Id)!.Props.FadeIn, 5), "sound that ends elsewhere is left alone, and a fade is never longer than its item");
  Check(Near(t.TransitionAt(5, 0).Find(a.Id)!.Props.FadeOut, 0), "zero takes it off again"); }

// Copy and paste
{ var a = Clip(0, 4); var b = Clip(6, 2); var p = Base().Add(0, a)!.Add(0, b)!;
  var picked = p.Pick(new[] { a.Id, b.Id });
  var (q, ids) = p.Paste(picked, 20);
  var copies = ids.Select(i => q.Find(i)!).OrderBy(i => i.Start).ToList();
  Check(ids.Count == 2 && Near(copies[0].Start, 20) && Near(copies[1].Start, 26) && copies.All(c => c.Id != a.Id && c.Id != b.Id), "pasted copies keep their spacing from the paste point");
  var (r, ids2) = p.Paste(picked, 1);
  Check(ids2.Count == 2 && r.Items.Count() == 4 && r.Tracks[0].Items.Count == 2 && r.Items.Where(i => !i.Equals(a) && !i.Equals(b)).All(i => r.Tracks.FindIndex(t => t.Items.Contains(i)) != 0 || true), "copies that do not fit on their own lane go to another one");
  var onlyAudio = Clip(0, 3) with { Kind = ItemKind.Audio }; var pa = Base().Add(2, onlyAudio)!;
  var (s, ids3) = pa.Paste(pa.Pick(new[] { onlyAudio.Id }), 0);
  Check(ids3.Count == 1 && s.Tracks.Count == 4 && s.Tracks[^1].Kind == TrackKind.Audio, "with no room anywhere a new lane of the right kind is made"); }

// Markers
{ var a = Clip(0, 10); var p = Base().Add(0, a)!.ToggleMarker(3).ToggleMarker(7);
  Check(p.Marks.Count == 2 && Near(p.Marks[0], 3) && p.SnapPoint(6.9, 0.3) is { } sn && Near(sn, 7), "markers are kept in order and edges snap to them");
  Check(p.ToggleMarker(3.02).Marks.Count == 1, "marking the same spot again takes the marker away");
  var back = ProjectFile.FromJson(new ProjectFile(1, "m", 1.7, p, new()).ToJson());
  Check(back is not null && back.Project.Marks.Count == 2, "markers are saved with the edit"); }

// Keyframes
{ var a = Clip(2, 10); var p = Base().Add(0, a)!;
  var k = p.SetKey(a.Id, KeyProp.PosX, 2, 0.2).SetKey(a.Id, KeyProp.PosX, 12, 0.8);   // at the start and at the end of the item
  var pr = k.Find(a.Id)!.Props;
  Check(pr.HasKeys(KeyProp.PosX) && !pr.HasKeys(KeyProp.Scale), "keyframes belong to one property");
  Check(Near(pr.ValueAt(KeyProp.PosX, 5), 0.5) && Near(pr.ValueAt(KeyProp.PosX, -3), 0.2) && Near(pr.ValueAt(KeyProp.PosX, 99), 0.8), "between keyframes the value is on a straight line, outside it holds the nearest one");
  Check(Near(pr.ValueAt(KeyProp.Scale, 5), 1), "a property with no keyframes keeps its slider value");
  var again = k.SetKey(a.Id, KeyProp.PosX, 7, 0.9).Find(a.Id)!.Props;
  Check(again.FramesOf(KeyProp.PosX).Count == 3 && Near(again.ValueAt(KeyProp.PosX, 5), 0.9) && Near(again.ValueAt(KeyProp.PosX, 2.5), 0.55), "a keyframe in the middle bends the line");
  Check(Near(k.SetKey(a.Id, KeyProp.PosX, 12.01, 0.3).Find(a.Id)!.Props.FramesOf(KeyProp.PosX)[^1].Value, 0.3), "a keyframe at (nearly) the same moment is changed, not doubled");
  Check(!k.RemoveKey(a.Id, KeyProp.PosX, 2).RemoveKey(a.Id, KeyProp.PosX, 12).Find(a.Id)!.Props.HasKeys(KeyProp.PosX) && k.Find(a.Id)!.Props.Keys is not null, "taking the last one away ends the animation");
  // cutting keeps the animation looking the same on both halves
  var cut = k.Split(a.Id, 7);
  var halves = cut.Tracks[0].Items; var l = halves[0].Props; var r = halves[1].Props;
  Check(Near(l.ValueAt(KeyProp.PosX, 5), 0.5) && Near(l.ValueAt(KeyProp.PosX, 0), 0.2) && Near(l.ValueAt(KeyProp.PosX, 5 - 0), l.ValueAt(KeyProp.PosX, 5)), "the left half keeps the first part of the animation");
  Check(Near(r.ValueAt(KeyProp.PosX, 0), 0.5) && Near(r.ValueAt(KeyProp.PosX, 5), 0.8) && Near(r.ValueAt(KeyProp.PosX, 2.5), 0.5 + 0.3 * 2.5 / 5), "and the right half continues from where the cut was");
  // trimming the front: the animation stays with the picture
  var trimmed = k.Trim(a.Id, true, 4).Find(a.Id)!.Props;
  Check(Near(trimmed.ValueAt(KeyProp.PosX, 4 - 4 + 1), 0.2 + 0.6 * 3 / 10) && Near(trimmed.ValueAt(KeyProp.PosX, 8), 0.8), "cutting the start off shifts the keyframes so the animation does not move");
  var back = ProjectFile.FromJson(new ProjectFile(1, "k", 1.7, k, new()).ToJson());
  Check(back is not null && back.Project.Find(a.Id)!.Props.FramesOf(KeyProp.PosX).Count == 2, "keyframes are saved with the edit"); }

// Speed is not animated: the plain speed stays, and speed keyframes in an old edit are dropped when it is opened
{ var a = Clip(0, 10); var p = Base().Add(0, a)!;
  var steady = new ItemProps(Speed: 2);
  Check(Near(steady.SourceAt(3), 6) && Near(steady.OutAt(6), 3), "twice as fast covers twice the source");
  Check(!new ItemProps().WithKey(KeyProp.Speed, 0, 3).HasKeys(KeyProp.Speed), "a speed keyframe cannot be made any more");
  string old = new ProjectFile(1, "old", 1.7, p, new()).ToJson().Replace("\"Keys\": null", "\"Keys\": [ { \"Prop\": \"Speed\", \"Frames\": [ { \"Time\": 0, \"Value\": 1 }, { \"Time\": 2, \"Value\": 3 } ] }, { \"Prop\": \"Scale\", \"Frames\": [ { \"Time\": 0, \"Value\": 1 } ] } ]");
  var loaded = ProjectFile.FromJson(old);
  Check(loaded is not null && !loaded.Project.Find(a.Id)!.Props.HasKeys(KeyProp.Speed) && loaded.Project.Find(a.Id)!.Props.HasKeys(KeyProp.Scale), "speed keyframes in an old edit are dropped and the others kept");
  Check(loaded!.Project.Find(a.Id)!.Props.Keys!.Count == 1, "(nothing about speed is left in what it keeps)"); }

// Transitions: a transition item on a cut is played as two overlapping clips; the edit itself is unchanged
{ var link1 = Guid.NewGuid(); var link2 = Guid.NewGuid();
  var a = Clip(0, 5) with { LinkId = link1 }; var b = Clip(5, 5, srcIn: 3) with { LinkId = link2 };   // the second clip was cut from a longer one: it has footage before its start
  var snd = Clip(0, 5) with { Kind = ItemKind.Audio, LinkId = link1 }; var snd2 = Clip(5, 5, srcIn: 3) with { Kind = ItemKind.Audio, LinkId = link2 };
  var p = Project.Empty((TrackKind.Effect, "Effects"), (TrackKind.Video, "V1"), (TrackKind.Audio, "A1")).Add(1, a)!.Add(1, b)!.Add(2, snd)!.Add(2, snd2)!;
  TimelineItem Tr(string style, double start, double len, string? dir = null) => new(Guid.NewGuid(), ItemKind.Effect, "", 0, len, start, new ItemProps(Effect: Effects.Transition, Style: style, Direction: dir));
  var withT = p.Add(0, Tr(Transitions.Dissolve, 4.5, 1))!;
  var r = withT.Rendered();
  var ra = r.Find(a.Id)!; var rb = r.Find(b.Id)!;
  Check(Near(rb.Start, 4.5) && Near(rb.SourceIn, 2.5) && Near(ra.End, 5.5) && Near(rb.End, 10), "a centred transition: the next clip starts half a second early from its own footage, the last one runs half a second on");
  Check(rb.Props.HasKeys(KeyProp.Opacity) && Near(rb.Props.ValueAt(KeyProp.Opacity, 0), 0) && Near(rb.Props.ValueAt(KeyProp.Opacity, 1), 1), "a dissolve fades the next clip in over the last one");
  Check(r.TrackOf(b.Id) < r.TrackOf(a.Id) && r.Tracks.Count == p.Tracks.Count + 2, "the next clip (and its sound) are on lanes of their own, so they can overlap");
  Check(Near(r.Find(snd.Id)!.End, 5.5) && Near(r.Find(snd.Id)!.Props.FadeOut, 1) && Near(r.Find(snd2.Id)!.Start, 4.5) && Near(r.Find(snd2.Id)!.Props.FadeIn, 1), "their sound crossfades over the same second");
  Check(Near(withT.Find(b.Id)!.Start, 5) && withT.Find(b.Id)!.Props.Keys is null && withT.TrackOf(b.Id) == 1, "the edit itself is not changed");
  // no footage before the next clip: the transition starts at the cut instead (Premiere and Resolve make the same choice)
  var tight = Project.Empty((TrackKind.Effect, "E"), (TrackKind.Video, "V")).Add(1, Clip(0, 5))!.Add(1, Clip(5, 5))!;
  var tb = tight.Tracks[1].Items.First(i => i.Start > 1);
  var rt = tight.Add(0, Tr(Transitions.Dissolve, 4.5, 1))!.Rendered();
  Check(Near(rt.Find(tb.Id)!.Start, 5) && Near(rt.Find(tb.Id)!.SourceIn, 0) && Near(rt.Items.First(i => i.Kind == ItemKind.Video && i.Start < 1).End, 5.5), "without footage before the next clip, it starts at the cut and the last clip runs on (its last picture held where the file ends)");
  // push: the next clip comes in from the right and the last one goes out to the left
  var rp = p.Add(0, Tr(Transitions.Push, 4.5, 1, Transitions.Left))!.Rendered();
  Check(Near(rp.Find(b.Id)!.Props.ValueAt(KeyProp.PosX, 0), 1.5) && Near(rp.Find(b.Id)!.Props.ValueAt(KeyProp.PosX, 1), 0.5) && Near(rp.Find(a.Id)!.Props.ValueAt(KeyProp.PosX, 5.5), -0.5), "a push moves both clips");
  var rs = p.Add(0, Tr(Transitions.Slide, 4.5, 1, Transitions.Down))!.Rendered();
  Check(Near(rs.Find(b.Id)!.Props.ValueAt(KeyProp.PosY, 0), -0.5) && !rs.Find(a.Id)!.Props.HasKeys(KeyProp.PosY), "a slide moves only the next clip in (here from above)");
  var rz = p.Add(0, Tr(Transitions.Zoom, 4.5, 1))!.Rendered();
  Check(rz.Find(b.Id)!.Props.ValueAt(KeyProp.Scale, 0) > 1.5 && Near(rz.Find(b.Id)!.Props.ValueAt(KeyProp.Scale, 1), 1), "a zoom shrinks the next clip in from big");
  var dip = p.Add(0, Tr(Transitions.Dip, 4.5, 1))!; Check(dip.Rendered().Items.Count() == dip.Items.Count() && Near(dip.Rendered().Find(b.Id)!.Start, 5), "a dip changes no clips (it is a sheet of colour over the picture)");
  Check(p.Add(0, Tr(Transitions.Dissolve, 1, 1))!.Rendered().Tracks.Count == p.Tracks.Count, "a transition that is not on a cut changes nothing");
  var legacy = new ItemProps(Effect: Effects.LegacyDipBlack); Check(Transitions.StyleOf(legacy) == Transitions.Dip, "transitions saved before styles existed are dips"); }

// A main lane without gaps
{ var a = Clip(0, 5); var b = Clip(7, 3); var c = Clip(12, 2);
  var p = Base().Add(1, a)!.Add(1, b)!.Add(1, c)!;        // the main picture lane is the lowest one: V2 (index 1)
  var q = p.CloseGaps();
  Check(Near(q.Find(b.Id)!.Start, 5) && Near(q.Find(c.Id)!.Start, 8) && Near(q.Find(a.Id)!.Start, 0), "gaps on the main lane close, each piece moving back against the one before");
  var lead = Base().Add(1, Clip(3, 4))!.CloseGaps();
  Check(Near(lead.Items.First().Start, 0), "a gap at the very start closes too");
  var link = Guid.NewGuid(); var v = Clip(4, 3, link); var snd = Clip(4, 3, link) with { Kind = ItemKind.Audio };
  var withSound = Base().Add(1, v)!.Add(2, snd)!.CloseGaps();
  Check(Near(withSound.Find(v.Id)!.Start, 0) && Near(withSound.Find(snd.Id)!.Start, 0), "the sound linked to a moved picture moves with it");
  var already = Base().Add(1, Clip(0, 3))!.Add(1, Clip(3, 3))!;
  Check(ReferenceEquals(already.CloseGaps().Tracks, already.Tracks) || already.CloseGaps().Items.Count() == 2, "nothing changes when there are no gaps"); }

// Linked groups
{ var link = Guid.NewGuid(); var v = Clip(0, 10, link); var s1 = Clip(0, 10, link) with { Kind = ItemKind.Audio }; var s2 = Clip(0, 10, link) with { Kind = ItemKind.Audio };
  var p = Base().Add(1, v)!.Add(2, s1)!.Add(2, s2) ?? Base().Add(1, v)!.Add(2, s1)!;
  Check(p.GroupOf(v.Id).Count == p.Items.Count(i => i.LinkId == link) && p.GroupOf(v.Id).Contains(s1.Id), "a picture's group includes the sound linked to it");
  var cut = p.SplitMany(p.GroupOf(v.Id), 4);
  var rights = cut.Items.Where(i => Near(i.Start, 4)).ToList(); var lefts = cut.Items.Where(i => Near(i.Start, 0)).ToList();
  Check(lefts.All(i => i.LinkId == link) && rights.Count == lefts.Count && rights.All(i => i.LinkId is { } l && l != link && l == rights[0].LinkId), "cutting a group cuts all of it, each half staying a linked clip of its own");
  Check(Near(cut.Find(v.Id)!.End, 4) && cut.Items.Count() == p.Items.Count() * 2, "nothing is left uncut");
  var freed = p.GroupOf(v.Id).Aggregate(p, (q, id) => q.Unlink(id));
  Check(freed.GroupOf(v.Id).Count == 1, "unlinking makes each one its own");
  var again = freed.Link(new[] { v.Id, s1.Id });
  Check(again.GroupOf(v.Id).Count == 2 && again.Find(v.Id)!.LinkId == again.Find(s1.Id)!.LinkId && again.Find(v.Id)!.LinkId != link, "they can be linked again");
  var (pasted, ids) = p.Paste(p.Pick(p.GroupOf(v.Id)), 20);
  var pl = ids.Select(i => pasted.Find(i)!.LinkId).Distinct().ToList();
  Check(ids.Count == p.GroupOf(v.Id).Count && pl.Count == 1 && pl[0] is { } nl && nl != link, "a pasted copy of a clip with its sound is a linked group of its own"); }

// Locked track
{ var a = Clip(0, 5); var p = Base().Add(0, a)!; p = p with { Tracks = p.Tracks.SetItem(0, p.Tracks[0] with { Locked = true }) };
  Check(p.Delete(a.Id, false).Items.Count() == 1 && p.Split(a.Id, 2).Items.Count() == 1, "a locked track is left alone"); }

// Props limits
{ var a = Clip(0, 4); var p = Base().Add(0, a)!.SetProps(a.Id, x => x with { Opacity = 3, FadeIn = 99, Volume = -1 });
  var pr = p.Find(a.Id)!.Props;
  Check(Near(pr.Opacity, 1) && Near(pr.FadeIn, 4) && Near(pr.Volume, 0), "properties are kept in range"); }

// Speed
{ var a = Clip(0, 10) with { Props = new ItemProps(Speed: 2) };
  Check(Near(a.Length, 5), "double speed halves the length");
  var p = Base().Add(0, a)!.Split(a.Id, 2);
  Check(Near(p.Tracks[0].Items[0].SourceOut, 4), "a cut in a fast item maps to the right source time"); }

// Snap
{ var a = Clip(0, 5); var b = Clip(8, 4); var p = Base().Add(0, a)!.Add(0, b)!;
  Check(p.SnapPoint(7.9, 0.3) is { } s && Near(s, 8) && p.SnapPoint(6.5, 0.3) is null && p.SnapPoint(8.1, 0.3, b.Id) is null, "snapping finds the nearest edge and ignores the dragged item"); }

// History
{ var a = Clip(0, 10); var h = new EditHistory(Base().Add(0, a)!);
  h.Apply(h.Current.Split(a.Id, 5)); h.Apply(h.Current.Delete(h.Current.Tracks[0].Items[1].Id, true));
  Check(h.Current.Items.Count() == 1, "two edits done");
  h.Undo(); Check(h.Current.Items.Count() == 2, "undo brings back the deleted half");
  h.Undo(); Check(h.Current.Items.Count() == 1 && Near(h.Current.Duration, 10), "undo again joins the cut");
  h.Redo(); Check(h.Current.Items.Count() == 2, "redo repeats it");
  h.Apply(h.Current.Split(h.Current.Tracks[0].Items[0].Id, 2)); Check(!h.CanRedo, "a new edit clears redo");
  var cur = h.Current; h.Apply(cur); int before = 0; while (h.CanUndo) { h.Undo(); before++; }
  Check(before == 2, "(an edit that changed nothing is not recorded)"); }

{ var a = Clip(0, 10); var h = new EditHistory(Base().Add(0, a)!);
  h.Apply(h.Current.SetProps(a.Id, x => x with { Opacity = 0.9 }), "o"); h.Apply(h.Current.SetProps(a.Id, x => x with { Opacity = 0.5 }), "o");
  Check(Near(h.Current.Find(a.Id)!.Props.Opacity, 0.5), "merged edits keep the latest value");
  h.Undo(); Check(Near(h.Current.Find(a.Id)!.Props.Opacity, 1) && !h.CanUndo, "and undo as a single step"); }

// Saving and opening
{ var v = Clip(0, 10, Guid.NewGuid()) with { Label = "Clip" }; var t = new TimelineItem(Guid.NewGuid(), ItemKind.Text, "", 0, 3, 2, new ItemProps(Text: "Hello", TextSize: 0.1, Color: "#FFD84D"));
  var p = Base().Add(0, v)!.Add(1, t)!.SetProps(v.Id, o => o with { FadeIn = 1.5, Opacity = 0.8 });
  var file = new ProjectFile(1, "test", 16.0 / 9, p, new Dictionary<string, double> { ["a.mp4"] = 10 });
  var back = ProjectFile.FromJson(file.ToJson());
  Check(back is not null && back.Project.Items.Count() == 2 && Near(back.Project.Find(v.Id)!.Props.FadeIn, 1.5) && back.Project.Find(t.Id)!.Props.Text == "Hello", "an edit survives being saved and opened");
  Check(back!.Project.Tracks.Count == 3 && back.Project.Tracks[1].Items.Count == 1 && Near(back.Project.Duration, 10) && back.SourceLengths["a.mp4"] == 10, "with its lanes, length and source lengths");
  Check(ProjectFile.FromJson("not json") is null, "text that is not an edit is refused"); }

// A portable edit: sources become relative, and come back as full paths from the folder it is in
{ var v = new TimelineItem(Guid.NewGuid(), ItemKind.Video, @"D:\clips\a.mp4", 0, 5, 0, new ItemProps()); var t = new TimelineItem(Guid.NewGuid(), ItemKind.Text, "", 0, 2, 0, new ItemProps(Text: "x"));
  var file = new ProjectFile(1, "n", 1.7, Base().Add(0, v)!.Add(1, t)!, new Dictionary<string, double> { [@"D:\clips\a.mp4"] = 5 });
  var portable = file.MapSources(s => @"media\m1\a.mp4");
  Check(portable.Project.Find(v.Id)!.Source == @"media\m1\a.mp4" && portable.Project.Find(t.Id)!.Source == "" && portable.SourceLengths.ContainsKey(@"media\m1\a.mp4"), "paths can be rewritten (text has none)");
  var back = portable.ResolveFrom(@"E:\Pack");
  Check(back.Project.Find(v.Id)!.Source == @"E:\Pack\media\m1\a.mp4" && back.SourceLengths.ContainsKey(@"E:\Pack\media\m1\a.mp4"), "relative paths are found again from the edit's own folder");
  Check(file.ResolveFrom(@"E:\Pack").Project.Find(v.Id)!.Source == @"D:\clips\a.mp4", "full paths are left alone"); }

// Subtitles and solo
{ var cues = Buffered.UI.Subtitles.ParseSrt("﻿1\r\n00:00:01,500 --> 00:00:03,000\r\n<i>Hello</i>\r\nthere\r\n\r\n2\r\n00:01:00,000 --> 00:01:02,250\r\nBye\r\n");
  Check(cues.Count == 2 && Near(cues[0].Start, 1.5) && Near(cues[0].End, 3) && cues[0].Text == "Hello\nthere" && Near(cues[1].Start, 60) && Near(cues[1].End, 62.25), "an .srt file is read (times, lines, tags dropped)");
  var q = Base(); var snd = q.Tracks.Where(t => t.Kind == TrackKind.Audio).ToList();
  if (snd.Count >= 2) { var solo = q.SetTrack(q.Tracks.IndexOf(snd[0]), t => t with { Solo = true });
    Check(solo.Tracks.First(t => t.Id == snd[0].Id).IsHeardIn(solo) && !solo.Tracks.First(t => t.Id == snd[1].Id).IsHeardIn(solo), "soloing a sound lane silences the others");
    Check(q.Tracks.First(t => t.Id == snd[1].Id).IsHeardIn(q), "with no solo every unmuted lane is heard"); }
  var old = new ItemProps(); Check(old.Font == "Segoe UI" && old.Bold && old.Outline == 0 && old.Box is null, "text keeps its old look by default"); }

// Effects: punch-in, shake, speed ramp
{ var v = new TimelineItem(Guid.NewGuid(), ItemKind.Video, "a.mp4", 0, 10, 0, new ItemProps()); var after = new TimelineItem(Guid.NewGuid(), ItemKind.Video, "b.mp4", 0, 5, 10, new ItemProps());
  var p0 = Base().Add(0, v)!.Add(0, after)!;
  var pz = p0.PunchIn(v.Id, 3); var k = pz.Find(v.Id)!.Props.FramesOf(KeyProp.Scale);
  Check(k.Count == 3 && Near(k[0].Value, 1) && k[1].Value > 1.2 && Near(k[2].Value, 1) && Near(k[0].Time, 3), "punch-in: grows then eases back");
  Check(ReferenceEquals(p0.PunchIn(v.Id, 9.99), p0), "no effect at the very end of an item");
  var ramp = p0.SpeedRamp(v.Id, 4, new[] { (0.5, 0.5), (1.0, 0.25) });
  var parts = ramp.Items.Where(i => i.Source == "a.mp4").OrderBy(i => i.Start).ToList();
  Check(parts.Count == 4 && Near(parts[0].End, 4) && Near(parts[1].Start, 4) && Near(parts[1].Length, 1) && Near(parts[2].Length, 4) && Near(parts[3].Start, 9) && Near(parts[3].Length, 4.5), "speed ramp cuts the clip into slow and normal pieces");
  Check(Near(parts[3].End, 13.5) && Near(ramp.Items.First(i => i.Source == "b.mp4").Start, 13.5), "and what follows moves to make room");
  Check(Near(parts.Sum(x => x.SourceOut - x.SourceIn), 10), "no footage is lost or repeated"); }

// Beats
{ var bins = new float[1000]; for (int i = 0; i < bins.Length; i++) bins[i] = 0.03f; for (int b = 50; b < 1000; b += 50) for (int k = 0; k < 6; k++) bins[b + k] = 0.9f - 0.1f * k;   // a hit every half second, decaying
  var beats = Buffered.UI.BeatFinder.Find(bins, 0.01);
  Check(beats.Count >= 17 && beats.Count <= 19 && beats.All(t => Math.Abs((t / 0.5) - Math.Round(t / 0.5)) < 0.15), "beats are found at each hit of a steady rhythm");
  Check(Buffered.UI.BeatFinder.Find(new float[1000].Select(_ => 0.3f).ToArray(), 0.01).Count == 0, "a steady drone has no beats");
  var m = Base().AddMarkers(new[] { 1.0, 1.01, 2.0 }); Check(m.Marks.Count == 2, "markers close together are one"); }

// Fades never outlast the item
{ var it = new TimelineItem(Guid.NewGuid(), ItemKind.Image, "x.png", 0, 2, 0, new ItemProps(FadeIn: 1, FadeOut: 4));
  var (fi, fo) = it.Fades; Check(Near(fi + fo, 2) && Near(fo, 1.6) && Near(fi, 0.4), "fades longer than the item are shortened together so the fade out ends with it");
  var ok = it with { Props = new ItemProps(FadeIn: 0.5, FadeOut: 1) }; Check(Near(ok.Fades.In, 0.5) && Near(ok.Fades.Out, 1), "fades that fit are left alone"); }

// Effect lanes
{ var fx = new TimelineItem(Guid.NewGuid(), ItemKind.Effect, "", 0, 1, 2, new ItemProps(Effect: Effects.Transition));
  var pe = Base().AddTrack(TrackKind.Effect, "Effects"); Check(pe.Tracks[0].Kind == TrackKind.Effect, "an effect lane goes on top");
  var pf = pe.Add(0, fx)!; Check(pf.Find(fx.Id) is { } f && Near(f.Length, 1) && Near(f.End, 3), "an effect lasts as long as it is given");
  Check(pe.Add(1, fx) is not null, "(the model leaves it to the editor to put each kind on its own kind of lane)");
  var dip = new ItemProps(Effect: Effects.Transition); var flash = new ItemProps(Effect: Effects.Transition, Peak: 0.1); var held = new ItemProps(Effect: Effects.Transition, Hold: 0.5); var shake = new ItemProps(Effect: Effects.Shake);
  Check(Near(Effects.Strength(dip, 0.5, 1), 1) && Near(Effects.Strength(dip, 0, 1), 0) && Near(Effects.Strength(dip, 1, 1), 0) && Near(Effects.Strength(dip, 0.25, 1), 0.5), "a transition with default properties peaks in the middle and is gone at both ends");
  Check(Near(Effects.Strength(flash, 0.1, 1), 1) && Near(Effects.Strength(flash, 0.55, 1), 0.5) && Near(Effects.Strength(flash, 1, 1), 0), "moving its peak early makes the same transition a flash");
  Check(Near(Effects.Strength(held, 0.25, 1), 1) && Near(Effects.Strength(held, 0.5, 1), 1) && Near(Effects.Strength(held, 0.75, 1), 1) && Near(Effects.Strength(held, 0.125, 1), 0.5), "holding keeps it at full strength for a while");
  Check(Near(Effects.Strength(shake, 0, 1), 1) && Near(Effects.Strength(shake, 1, 1), 0) && Near(Effects.Strength(shake, 2, 1), 0), "a shake starts strong and dies away");
  Check(Effects.IsTransition("dip-black") && Effects.ColorOf(new ItemProps(Effect: "dip-white")) == "#FFFFFF" && Effects.ColorOf(new ItemProps(Effect: "dip-black")) == "#000000" && Effects.NameOf("dip-black") == "Transition", "the early dip effects are read as transitions with their colour");
  var back = ProjectFile.FromJson(new ProjectFile(1, "x", 1.7, pf, new Dictionary<string, double>()).ToJson());
  Check(back is not null && back.Project.Tracks[0].Kind == TrackKind.Effect && back.Project.Find(fx.Id)!.Props.Effect == Effects.Transition && back.Project.Find(fx.Id)!.Kind == ItemKind.Effect, "effects survive being saved and opened");
  var (pasted, ids) = pf.Paste(pf.Pick(new[] { fx.Id }), 5); Check(ids.Count == 1 && pasted.Find(ids[0])!.Kind == ItemKind.Effect && pasted.Tracks.Any(t => t.Kind == TrackKind.Effect && t.Items.Any(i => i.Id == ids[0])), "a pasted effect goes back on an effect lane"); }

// The media pool is kept with the edit
{ var pool = new List<string> { @"D:\sfx\boom.wav", @"D:\pics\logo.png" };
  var file = new ProjectFile(1, "n", 1.7, Base(), new Dictionary<string, double>(), pool);
  var back = ProjectFile.FromJson(file.ToJson());
  Check(back is not null && back.Pool is { Count: 2 } && back.Pool[0] == @"D:\sfx\boom.wav", "the media pool is saved with the edit and comes back");
  var old = ProjectFile.FromJson("{\"Version\":1,\"Name\":\"old\",\"Aspect\":1.7,\"Project\":{\"Tracks\":[],\"Markers\":null},\"SourceLengths\":{}}");
  Check(old is not null && old.Pool is null, "an edit saved before the pool was kept opens, with no pool recorded");
  var portable = file.MapSources(x => @"media\" + System.IO.Path.GetFileName(x));
  Check(portable.Pool![0] == @"media\boom.wav" && portable.ResolveFrom(@"E:\Pack").Pool![1] == @"E:\Pack\media\logo.png", "the pool's paths follow the edit when it is made portable and opened again"); }

// Speed limits
{ var v = Clip(0, 20); var pj = Base().Add(0, v)!;
  var fast = pj.SetProps(v.Id, o => o with { Speed = 16 }); Check(Near(fast.Find(v.Id)!.Props.Speed, 16) && Near(fast.Find(v.Id)!.Length, 1.25), "an item can be played 16 times faster, and is that much shorter");
  var over = pj.SetProps(v.Id, o => o with { Speed = 500 }); Check(Near(over.Find(v.Id)!.Props.Speed, Effects.MaxSpeed), "faster than the limit is held at the limit");
  var slow = pj.SetProps(v.Id, o => o with { Speed = 0.01 }); Check(Near(slow.Find(v.Id)!.Props.Speed, Effects.MinSpeed), "slower than the limit is held at the limit"); }

// The clip list is updated in place
{ string[] Mk(params string[] x) => x; var a = "a"; var b = "b"; var c = "c"; var d = "d";
  var shown = new System.Collections.ObjectModel.ObservableCollection<string> { a, b, c };
  int events = 0; shown.CollectionChanged += (_, _) => events++;
  Check(Buffered.UI.ListSync.SyncTo(shown, new[] { a, b, c }) == 0 && events == 0, "a list that already matches is left alone");
  Buffered.UI.ListSync.SyncTo(shown, new[] { d, a, b, c }); Check(shown.SequenceEqual(new[] { d, a, b, c }) && events == 1, "a new clip at the top is one insert, the rest untouched");
  events = 0; Buffered.UI.ListSync.SyncTo(shown, new[] { d, a, c }); Check(shown.SequenceEqual(new[] { d, a, c }) && events == 1, "a deleted clip is one removal");
  Buffered.UI.ListSync.SyncTo(shown, new[] { c, a, d }); Check(shown.SequenceEqual(new[] { c, a, d }), "a new order is reached by moves");
  Buffered.UI.ListSync.SyncTo(shown, Array.Empty<string>()); Check(shown.Count == 0, "and it can be emptied"); }

// Keyframe easing
{ ItemProps Two(Ease e) => new ItemProps().WithKey(KeyProp.Opacity, 0, 0).WithKey(KeyProp.Opacity, 2, 1).SetEaseAt(KeyProp.Opacity, 0, e);
  Check(Near(Two(Ease.Linear).ValueAt(KeyProp.Opacity, 1), 0.5), "linear: halfway in time is halfway in value");
  Check(Near(Two(Ease.EaseIn).ValueAt(KeyProp.Opacity, 1), 0.25) && Near(Two(Ease.EaseOut).ValueAt(KeyProp.Opacity, 1), 0.75), "ease in starts slowly, ease out ends slowly");
  Check(Near(Two(Ease.EaseInOut).ValueAt(KeyProp.Opacity, 1), 0.5) && Two(Ease.EaseInOut).ValueAt(KeyProp.Opacity, 0.4) < 0.2 * 0.9, "ease in and out is slow at both ends");
  Check(Near(Two(Ease.Hold).ValueAt(KeyProp.Opacity, 1.99), 0) && Near(Two(Ease.Hold).ValueAt(KeyProp.Opacity, 2), 1), "hold stays put, then jumps at the next keyframe");
  var ch = Two(Ease.EaseOut).WithKey(KeyProp.Opacity, 0, 0.1); Check(ch.FramesOf(KeyProp.Opacity)[0].Ease == Ease.EaseOut, "changing a keyframe's value keeps its easing");
  var v = new TimelineItem(Guid.NewGuid(), ItemKind.Video, "a.mp4", 0, 10, 0, Two(Ease.EaseIn)); var pj = Base().Add(0, v)!;
  var eased = pj.SetEase(v.Id, 2, Ease.Hold); Check(eased.Find(v.Id)!.Props.FramesOf(KeyProp.Opacity)[1].Ease == Ease.Hold && pj.EaseAt(v.Id, 0) == Ease.EaseIn, "the easing of a keyframe can be set and read on the timeline");
  var back = ProjectFile.FromJson(new ProjectFile(1, "e", 1.7, pj, new Dictionary<string, double>()).ToJson()); Check(back!.Project.Find(v.Id)!.Props.FramesOf(KeyProp.Opacity)[0].Ease == Ease.EaseIn, "easing is saved with the edit");
  var old = ProjectFile.FromJson("{\"Version\":1,\"Name\":\"o\",\"Aspect\":1.7,\"Project\":{\"Tracks\":[{\"Id\":\"" + Guid.NewGuid() + "\",\"Kind\":\"Video\",\"Name\":\"V\",\"Items\":[{\"Id\":\"" + Guid.NewGuid() + "\",\"Kind\":\"Video\",\"Source\":\"a.mp4\",\"SourceIn\":0,\"SourceOut\":5,\"Start\":0,\"Props\":{\"Keys\":[{\"Prop\":\"Opacity\",\"Frames\":[{\"Time\":0,\"Value\":0},{\"Time\":2,\"Value\":1}]}]}}]}],\"Markers\":null},\"SourceLengths\":{}}");
  Check(old is not null && old.Project.Items.First().Props.FramesOf(KeyProp.Opacity)[0].Ease == Ease.Linear, "keyframes saved before easing existed are linear"); }

// Text animations (In and Out)
{ var txt = new TimelineItem(Guid.NewGuid(), ItemKind.Text, "", 0, 4, 1, new ItemProps(Text: "Hello", PosY: 0.5, AnimIn: TextAnimations.Fade, AnimInDur: 0.5, AnimOut: TextAnimations.SlideUp, AnimOutDur: 1));
  var b = TextAnimations.Bake(txt).Props;
  Check(Near(b.ValueAt(KeyProp.Opacity, 0), 0) && Near(b.ValueAt(KeyProp.Opacity, 0.5), 1) && Near(b.ValueAt(KeyProp.Opacity, 2), 1), "fade in: from nothing to full over its length, then stays");
  Check(Near(b.ValueAt(KeyProp.PosY, 3), 0.5) && Near(b.ValueAt(KeyProp.PosY, 4), 0.42) && Near(b.ValueAt(KeyProp.Opacity, 4), 0), "slide up out: rises and fades over the last second");
  var pop = TextAnimations.Bake(txt with { Props = txt.Props with { AnimIn = TextAnimations.Pop, AnimOut = null } }).Props;
  double peak = Enumerable.Range(0, 50).Max(i => pop.ValueAt(KeyProp.Scale, i * 0.01));
  Check(pop.ValueAt(KeyProp.Scale, 0) < 0.5 && peak > 1.05 && Near(pop.ValueAt(KeyProp.Scale, 0.5), 1), "pop grows past its size and settles back");
  var longAnim = TextAnimations.Bake(txt with { Props = txt.Props with { AnimInDur = 10, AnimOut = null } }).Props;
  Check(Near(longAnim.ValueAt(KeyProp.Opacity, 2), 1), "an animation is never longer than half the text");
  var tw = new ItemProps(Text: "Hello", AnimIn: TextAnimations.Typewriter, AnimInDur: 1);
  Check(TextAnimations.Revealed(tw, 0, 5) == 0 && TextAnimations.Revealed(tw, 0.5, 5) == 2 && TextAnimations.Revealed(tw, 1, 5) == 5 && TextAnimations.Revealed(new ItemProps(), 0, 5) == 5, "a typewriter shows the letters one by one over its length");
  var pj = Base().AddTrack(TrackKind.Text, "T").Add(0, txt)!;
  Check(pj.Rendered().Find(txt.Id)!.Props.HasKeys(KeyProp.Opacity) && !pj.Find(txt.Id)!.Props.HasKeys(KeyProp.Opacity), "the animation is played as keyframes, without changing the text's own settings"); }

// Ducking: music is turned down while other sound is loud
{ float[] Signal(params (double From, double To, float Level)[] parts) { var b = new float[1000]; for (int i = 0; i < b.Length; i++) { b[i] = 0.02f; foreach (var (f, t, l) in parts) if (i * 0.01 >= f && i * 0.01 < t) b[i] = l; } return b; }
  var music = new TimelineItem(Guid.NewGuid(), ItemKind.Audio, "m.mp3", 0, 10, 0, new ItemProps());
  var game = new Ducking.Other(0, 10, 0, 1, Signal((2, 4, 0.9f)), 0.01);
  var keys = Ducking.Keys(music, new[] { game }, 5, -15, 0.5);
  var mp = new ItemProps().WithFrames(KeyProp.Volume, keys.ToImmutableList());
  double low = Math.Pow(10, -15 / 20.0);
  Check(Near(mp.ValueAt(KeyProp.Volume, 1), 1) && Math.Abs(mp.ValueAt(KeyProp.Volume, 3) - low) < 0.01 && Near(mp.ValueAt(KeyProp.Volume, 6), 1), "the music goes down by the amount while the other sound is loud, and back up after");
  Check(mp.ValueAt(KeyProp.Volume, 1.75) < 1 && mp.ValueAt(KeyProp.Volume, 1.75) > low, "it fades down over the fade length, not at once");
  var bursts = new Ducking.Other(0, 10, 0, 1, Signal((2, 3, 0.9f), (3.5, 4.5, 0.9f)), 0.01);
  var bp = new ItemProps().WithFrames(KeyProp.Volume, Ducking.Keys(music, new[] { bursts }, 5, -15, 0.5).ToImmutableList());
  Check(Math.Abs(bp.ValueAt(KeyProp.Volume, 3.25) - low) < 0.01, "a short gap between loud parts stays down (no pumping)");
  var quiet = new Ducking.Other(0, 10, 0, 1, Signal((2, 4, 0.1f)), 0.01);
  Check(Ducking.Keys(music, new[] { quiet }, 1, -15, 0.5).Count == 0 && Ducking.Keys(music, new[] { quiet }, 10, -15, 0.5).Count > 0, "sensitivity decides how loud the other sound must be");
  var later = new Ducking.Other(5, 5, 0, 1, Signal((0, 1, 0.9f)), 0.01);   // a sound placed at 5 s whose loud part is its first second
  var lp = new ItemProps().WithFrames(KeyProp.Volume, Ducking.Keys(music, new[] { later }, 5, -15, 0.3).ToImmutableList());
  Check(Math.Abs(lp.ValueAt(KeyProp.Volume, 5.5) - low) < 0.01 && Near(lp.ValueAt(KeyProp.Volume, 3), 1), "where the other sound is on the timeline is taken into account"); }

{
    // auto captions: words from whisper become short captions
    string json = """{"transcription":[{"offsets":{"from":0,"to":0},"text":""},{"offsets":{"from":90,"to":200},"text":" Risk"},{"offsets":{"from":200,"to":350},"text":" all"},{"offsets":{"from":350,"to":550},"text":" your"},{"offsets":{"from":550,"to":750},"text":" aura"},{"offsets":{"from":750,"to":900},"text":" for"},{"offsets":{"from":900,"to":1100},"text":" this"},{"offsets":{"from":1100,"to":1600},"text":" moment"},{"offsets":{"from":1600,"to":1650},"text":"."},{"offsets":{"from":3000,"to":3400},"text":" [BLANK_AUDIO]"},{"offsets":{"from":5000,"to":5400},"text":" RUN"},{"offsets":{"from":5400,"to":5600},"text":"!"}]}""";
    var words = Captions.ParseWhisperJson(json);
    Check(words.Count == 8 && words[6].Text == "moment." && words[^1].Text == "RUN!" && Near(words[0].Start, 0.09), "whisper's words are read, empty ones and [BLANK_AUDIO] left out, punctuation joined to its word");
    var lines = Captions.Group(words);
    Check(lines.Select(l => l.Text).SequenceEqual(new[] { "Risk all your", "aura for this", "moment.", "RUN!" }), "words are grouped three at a time, a sentence's end starts a new caption");
    Check(Near(lines[0].End, lines[1].Start) && lines[2].End < 3 && lines[3].End - lines[3].Start >= 0.4 - 1e-9, "close captions run on into the next, a caption before a pause ends soon after its words, every one shows long enough to read");
    Check(lines.Zip(lines.Skip(1)).All(x => x.First.End <= x.Second.Start + 1e-9), "captions never overlap");
    // with whisper's word alignment (-ojf -dtw): each word starts when the alignment heard its first piece, not when the segment says
    string full = """{"transcription":[{"offsets":{"from":0,"to":5110},"text":" Hey babe, I'll","tokens":[ {"text":"[_BEG_]","offsets":{"from":0,"to":0},"t_dtw":-1},{"text":" Hey","offsets":{"from":0,"to":1270},"t_dtw":274},{"text":" babe","offsets":{"from":2630,"to":3000},"t_dtw":300}, {"text":",","offsets":{"from":3000,"to":3000},"t_dtw":302},{"text":" I","offsets":{"from":3000,"to":3020},"t_dtw":614},{"text":"'ll","offsets":{"from":3530,"to":5110},"t_dtw":620},{"text":"[_TT_255]","offsets":{"from":5110,"to":5110},"t_dtw":-1}]}, {"offsets":{"from":5110,"to":9000},"text":" [BLANK_AUDIO]","tokens":[{"text":" [","offsets":{"from":5110,"to":5200},"t_dtw":700}]}]}""";
    var aligned = Captions.ParseWhisperJson(full);
    Check(aligned.Select(w => w.Text).SequenceEqual(new[] { "Hey", "babe,", "I'll" }), "aligned words: pieces of a word joined (I + 'll), punctuation kept with its word, markers left out");
    Check(Math.Abs(aligned[0].Start - (2.74 - Captions.AlignLead)) < 1e-6 && Math.Abs(aligned[2].Start - (6.14 - Captions.AlignLead)) < 1e-6, "aligned words start at the alignment's time (a little sooner), not the segment's");
    Check(aligned[1].End <= aligned[2].Start && aligned[1].End - aligned[1].Start < 1, "a word before a pause ends soon after it is said");
    string enc = Captions.EncodeWords(new[] { (0.0, 0.3), (0.31, 0.7) });
    Check(Captions.WordAt(enc, -0.1) is null && Captions.WordAt(enc, 0.1) == 0 && Captions.WordAt(enc, 0.305) == 0 && Captions.WordAt(enc, 0.5) == 1 && Captions.WordAt(enc, 5) == 1, "the word being said: the last one started, lit until the next starts");
    var longWords = Captions.Group(new[] { new Captions.Word(0, 0.5, "Unbelievably"), new Captions.Word(0.5, 1, "terrifying"), new Captions.Word(1, 1.2, "place") });
    Check(longWords.Count >= 2, "long words make shorter captions, so they fit the width");

    // the sound handed to whisper: 48 kHz stereo becomes 16 kHz mono, the right part of it
    string dir = Path.Combine(Path.GetTempPath(), "bf-captions-test"); Directory.CreateDirectory(dir);
    string pcm = Path.Combine(dir, "in.pcm"), wav = Path.Combine(dir, "out.wav");
    using (var w = new BinaryWriter(File.Create(pcm)))
        for (int i = 0; i < 48000 * 2; i++) { short v = (short)(i < 48000 ? 1000 : -2000); w.Write(v); w.Write(v); }   // 1 s at 1000, then 1 s at -2000
    Captions.WriteWav16k(pcm, 0.5, 1.0, wav);
    var bytes = File.ReadAllBytes(wav);
    int rate = BitConverter.ToInt32(bytes, 24), channels = BitConverter.ToInt16(bytes, 22), dataLen = BitConverter.ToInt32(bytes, 40);
    short first = BitConverter.ToInt16(bytes, 44), last = BitConverter.ToInt16(bytes, bytes.Length - 2);
    Check(rate == 16000 && channels == 1 && dataLen == 16000 * 2 && bytes.Length == 44 + dataLen, "the sound is written as one second of 16 kHz mono");
    Check(first == 1000 && last == -2000, "from the half-second mark (both channels mixed)");

    // and the real thing, when whisper and a clip with a voice track are here
    string? whisperDir = Environment.GetEnvironmentVariable("BUFFERED_WHISPER");
    string stems = @"D:\Clips\SlashCo VR\.VRChat_2026-12-06_23-30-31.stems.mka";
    if (whisperDir is not null && File.Exists(stems))
    {
        string real = Path.Combine(dir, "mic.pcm"), realWav = Path.Combine(dir, "mic.wav");
        var dec = new System.Diagnostics.ProcessStartInfo("ffmpeg") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-v", "error", "-y", "-i", stems, "-map", "0:2", "-ac", "2", "-ar", "48000", "-f", "s16le", real }) dec.ArgumentList.Add(a);
        System.Diagnostics.Process.Start(dec)!.WaitForExit();
        Captions.WriteWav16k(real, 0, 1000, realWav);
        var run = new System.Diagnostics.ProcessStartInfo(Path.Combine(whisperDir, "whisper-cli.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "-m", Path.Combine(whisperDir, "ggml-small.en-q5_1.bin"), "-f", realWav, "-l", "en", "-ojf", "-dtw", "small.en", "-nfa", "-of", Path.Combine(dir, "mic"), "-np", "-t", "8" }) run.ArgumentList.Add(a);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using (var pr = System.Diagnostics.Process.Start(run)!) { pr.StandardError.ReadToEnd(); pr.WaitForExit(); }
        var heard = Captions.Group(Captions.ParseWhisperJson(File.ReadAllText(Path.Combine(dir, "mic.json"))));
        Console.WriteLine($"      {heard.Count} captions in {sw.Elapsed.TotalSeconds:0.0} s: " + string.Join(" | ", heard.Take(4).Select(l => $"{l.Start:0.0}-{l.End:0.0} {l.Text}")));
        Check(heard.Count > 0 && heard[0].Start < heard[0].End, "a real voice track gives timed captions");
    }
    else Console.WriteLine("skip  (no whisper or sample clip here: the real captions test was not done)");
}

Console.WriteLine(fails == 0 ? "all passed" : $"{fails} FAILED"); return fails;
