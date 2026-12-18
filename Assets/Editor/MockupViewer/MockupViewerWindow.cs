using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace MirrorGame.Editor
{
  /// <summary>
  /// Mockup Viewer: local review loop between the user and Claude. Claude drops one folder per mockup into
  /// <c>Assets/_Mockups/{Name}/</c> (gitignored): a <c>mockup.json</c> (<see cref="Mockup"/>) plus its files
  /// (png/jpg, wav/mp3/ogg, prefab, a video as a "*.frames~" folder of jpg frames + fps.txt, anything else opens
  /// externally). The user rates every variant here; the window
  /// writes <c>feedback.json</c> next to it, which Claude reads back.
  /// Three views per mockup (Lightroom-style): LIST (compact rows, default for sound), GRID (cards with a size slider,
  /// default for images/prefabs) and FOCUS (one variant big + filmstrip + rating panel). Sound plays through a hidden
  /// AudioSource with a player bar (seek on the waveform, auto-next, loop, volume). Built for a fullscreen window.
  /// </summary>
  public class MockupViewerWindow : EditorWindow
  {
    public const string Root = "Assets/_Mockups";
    private const string Pref = "MirrorGame.MockupViewer.";
    // Avatar shown next to a prefab mockup for size; "" = none.
    public const string DefaultReference = "Assets/Prefabs/NPC.prefab"; // human, eyes at 1.67 m
    private const string ReferenceFolder = "Assets/Prefabs/Avatars";
    private static string ReferencePath
    {
      get => EditorPrefs.GetString(Pref + "Reference", DefaultReference);
      set => EditorPrefs.SetString(Pref + "Reference", value);
    }
    private const string VolumePref = Pref + "Volume";
    private const float SideW = 300f, TopH = 76f, FilterH = 60f, PlayerH = 104f, KeysH = 34f, PanelW = 460f, StripH = 150f, Pad = 28f, Gap = 22f;

    [Serializable] public class Variant { public string name, description; public string[] files; }
    [Serializable] public class Mockup { public string title, description, question; public float loop; public Variant[] variants; }   // loop > 0 overrides the slider
    [Serializable] public class VariantFeedback { public string name, rating = "", comment = ""; } // rating: "", Good, Tweak, No
    [Serializable] public class Feedback { public bool decided; public string overall = ""; public List<VariantFeedback> variants = new(); }

    private enum Kind { Other, Audio, Image, Prefab }
    private enum Pop { None, Settings, Overall }
    private enum Glyph { Play, Pause, Prev, Next, Left, Right }

    /// <summary>One variant with its files sorted by what the viewer does with them.</summary>
    private sealed class Item
    {
      public Variant v;
      public int index;
      public string title, artist;
      public readonly List<string> visuals = new();      // png/jpg/prefab paths
      public readonly List<Object> visualAssets = new();
      public readonly List<AudioClip> clips = new();
      public readonly List<string> others = new();       // opened externally
      public readonly List<string> videos = new();       // "*.frames~" folders: jpg frames + fps.txt (Unity's VideoPlayer does not run in edit mode)
      public AudioClip Clip => clips.Count > 0 ? clips[0] : null;
      public bool SoundOnly => clips.Count > 0 && visuals.Count == 0;
    }

    private sealed class Entry
    {
      public string folder, group, name;
      public Mockup data;
      public Feedback fb;
      public Kind kind;
      public List<Item> items; // lazy, loads the assets
      public int Count => data.variants.Length;
    }

    // ── Theme ──────────────────────────────────────────────────────────────────

    internal static class C
    {
      public static readonly Color Bg = H(0x131417), Side = H(0x1A1B1F), Top = H(0x17181C), Card = H(0x1C1D21), Card2 = H(0x222328),
        Line = H(0x2A2C31), Line2 = H(0x33363C), Text = H(0xECECEE), Sub = H(0xB5BAC1), Dim = H(0x7D828B), Faint = H(0x5E636C),
        Accent = H(0x4C8DFF), AccentText = H(0x8FB6FF), Sel = H(0x1D2433), Hover = H(0x24262C), Wave = H(0x3A3D45), Chip = H(0x25272C),
        Dark = H(0x0D0E10), Green = H(0x4CC38A), Amber = H(0xF2B33D), Red = H(0xE5534B);
      public static Color H(int rgb) => UI.Hex(rgb);
    }

    /// <summary>Flat IMGUI drawing helpers.</summary>
    internal static class UI
    {
      public static Color Hex(int rgb) => new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f);

      public static void Rounded(Rect r, Color fill, float radius = 6f)
      {
        if (Event.current.type == EventType.Repaint)
          GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, fill, 0f, radius);
      }

      public static void Outline(Rect r, Color color, float width = 1f, float radius = 6f)
      {
        if (Event.current.type == EventType.Repaint)
          GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, color, width, radius);
      }

      public static bool IsHover(Rect r) => r.Contains(Event.current.mousePosition);
    }

    private static readonly (string label, Color color)[] Ratings = { ("Good", C.Green), ("Tweak", C.Amber), ("No", C.Red) };
    private static readonly string[] Tabs = { "All", "Open", "Good", "Tweak", "No" };

    private static readonly Dictionary<(int, bool, Color, TextAnchor, bool), GUIStyle> Styles = new();

    /// <summary>Cached label style: size, bold, colour, anchor, word wrap.</summary>
    internal static GUIStyle T(int size, bool bold = false, Color? color = null, TextAnchor anchor = TextAnchor.MiddleLeft, bool wrap = false)
    {
      var key = (size, bold, color ?? C.Text, anchor, wrap);
      if (Styles.TryGetValue(key, out var s)) return s;
      s = new GUIStyle(EditorStyles.label)
      {
        fontSize = size, fontStyle = bold ? FontStyle.Bold : FontStyle.Normal, alignment = anchor, wordWrap = wrap, richText = true,
        clipping = TextClipping.Clip, padding = new RectOffset(), margin = new RectOffset(), fixedHeight = 0f
      };
      s.normal.textColor = s.hover.textColor = s.active.textColor = s.focused.textColor = key.Item3;
      return Styles[key] = s;
    }

    private static GUIStyle _field, _area, _quest;
    internal static GUIStyle Field => _field ??= Bare(EditorStyles.label, 14, new RectOffset(12, 12, 0, 0), TextAnchor.MiddleLeft, false);
    private static GUIStyle Area => _area ??= Bare(EditorStyles.label, 15, new RectOffset(14, 14, 12, 12), TextAnchor.UpperLeft, true);
    private static GUIStyle Quest => _quest ??= new GUIStyle(T(14, false, C.H(0xC9D7F5), TextAnchor.UpperLeft, true)) { padding = new RectOffset(16, 16, 14, 14) };

    /// <summary>Text field without the skin's box: the viewer paints its own background.</summary>
    internal static GUIStyle Bare(GUIStyle from, int size, RectOffset pad, TextAnchor anchor, bool wrap)
    {
      var s = new GUIStyle(from) { fontSize = size, padding = pad, alignment = anchor, wordWrap = wrap, border = new RectOffset(), margin = new RectOffset(), overflow = new RectOffset(), fixedHeight = 0f };
      foreach (var st in new[] { s.normal, s.hover, s.focused, s.active, s.onNormal, s.onHover, s.onFocused, s.onActive })
      {
        st.background = null;
        st.scaledBackgrounds = Array.Empty<Texture2D>();
        st.textColor = C.Text;
      }
      return s;
    }

    // ── State ──────────────────────────────────────────────────────────────────

    private readonly List<Entry> _entries = new();
    private readonly List<GameObject> _spawned = new();
    private readonly Dictionary<string, Texture2D> _thumbs = new();
    private readonly Dictionary<AudioClip, Texture2D> _waves = new();
    private Stage _stage;
    private Vector2 _sideScroll, _scroll;
    private double _t0, _lastTick;
    private float _pausedAt;
    // Viewport camera: RMB held = Unity-style fly (WASD/QE, Shift fast, wheel = speed).
    private readonly HashSet<KeyCode> _held = new();
    private bool _flying, _shift;
    private float _flySpeed = 10f;
    private bool _focusAnimates, _sheetDrawn, _scrollToSel, _wasPlaying;
    private int _focusFile, _cols = 1, _tab;
    // video: frames are read from disk into one texture when the shown frame changes
    private readonly Dictionary<string, (string[] frames, float fps)> _videos = new();
    private Texture2D _videoTex;
    private string _videoPath;
    private int _videoFrame = -1;
    private double _videoT0;
    private float _videoPausedAt;
    private bool _videoPaused;
    private string _lastFocusKey, _search = "";
    private Pop _pop;
    private Rect _popAnchor;

    [SerializeField] private string _selected, _focus, _sel; // mockup folder, variant shown big (null = overview), selected variant
    [SerializeField] private bool _paused;
    [SerializeField] private float _loop = 3f;

    [MenuItem("Mirror Game/Mockup Viewer")]
    public static void Open()
    {
      var w = GetWindow<MockupViewerWindow>("Mockup Viewer");
      w.minSize = new Vector2(1200, 700);
    }

    private void OnEnable()
    {
      wantsMouseMove = true;
      _t0 = EditorApplication.timeSinceStartup;
      _autoNext = EditorPrefs.GetBool(Pref + "AutoNext", true);
      _loopAudio = EditorPrefs.GetBool(Pref + "LoopAudio", false);
      EditorApplication.projectChanged += Reload;
      EditorApplication.update += Tick;
      Reload();
    }

    private void OnDisable()
    {
      EditorApplication.projectChanged -= Reload;
      EditorApplication.update -= Tick;
      StopClips();
      if (_audio) DestroyImmediate(_audio.gameObject);
      foreach (var t in _waves.Values) if (t) DestroyImmediate(t);
      _waves.Clear();
      ClearThumbs();
      if (_videoTex) DestroyImmediate(_videoTex);
      _stage?.Dispose();
      _stage = null;
    }

    private void OnFocus() => Reload();

    private void Tick()
    {
      double now = EditorApplication.timeSinceStartup;
      float dt = Mathf.Min((float)(now - _lastTick), 0.1f);
      _lastTick = now;
      if (_flying && _stage != null && _held.Count > 0)
      {
        var move = new Vector3(Axis(KeyCode.D, KeyCode.A), Axis(KeyCode.E, KeyCode.Q), Axis(KeyCode.W, KeyCode.S));
        _stage.Fly(move * (_flySpeed * (_shift ? 3f : 1f) * dt));
        Repaint();
      }
      bool playing = _audio && _audio.isPlaying;
      if (_wasPlaying && !playing && !_audioPaused) OnClipEnded();
      _wasPlaying = _audio && _audio.isPlaying;
      if ((!_paused && _focusAnimates) || _sheetDrawn || playing) Repaint(); // sprite strips ignore the prefab pause; audio = progress
    }

    private float Axis(KeyCode pos, KeyCode neg) => (_held.Contains(pos) ? 1f : 0f) - (_held.Contains(neg) ? 1f : 0f);

    // ── Data ───────────────────────────────────────────────────────────────────

    private Entry Current => _entries.FirstOrDefault(e => e.folder == _selected) ?? _entries.FirstOrDefault();

    private static bool IsAudio(string ext) => ext is ".wav" or ".mp3" or ".ogg";
    private static bool IsImage(string ext) => ext is ".png" or ".jpg" or ".jpeg";

    private void Reload()
    {
      _entries.Clear();
      if (Directory.Exists(Root))
        foreach (var dir in Directory.GetDirectories(Root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
          string folder = dir.Replace('\\', '/'), json = folder + "/mockup.json";
          if (!File.Exists(json)) continue;
          Mockup data;
          try { data = JsonUtility.FromJson<Mockup>(File.ReadAllText(json)); }
          catch (ArgumentException) { continue; }
          if (data == null) continue;
          data.variants ??= Array.Empty<Variant>();
          string title = string.IsNullOrEmpty(data.title) ? Path.GetFileName(folder) : data.title;
          int colon = title.IndexOf(": ", StringComparison.Ordinal);
          var ext = data.variants.SelectMany(v => v.files ?? Array.Empty<string>()).Select(f => Path.GetExtension(f).ToLowerInvariant()).ToList();
          _entries.Add(new Entry
          {
            folder = folder, data = data, fb = LoadFeedback(folder, data), name = title, group = colon > 0 ? title[..colon] : null,
            kind = ext.Contains(".prefab") ? Kind.Prefab : ext.Any(IsImage) || ext.Contains(".frames~") ? Kind.Image : ext.Any(IsAudio) ? Kind.Audio : Kind.Other,
          });
        }
      // "Music: Island Default" groups under "Music" only when several mockups share the prefix.
      var shared = _entries.Where(e => e.group != null).GroupBy(e => e.group).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
      foreach (var e in _entries)
        if (e.group != null && shared.Contains(e.group)) e.name = e.name[(e.group.Length + 2)..];
        else e.group = null;
      Repaint();
    }

    private static Feedback LoadFeedback(string folder, Mockup data)
    {
      string path = folder + "/feedback.json";
      var fb = File.Exists(path) ? JsonUtility.FromJson<Feedback>(File.ReadAllText(path)) ?? new Feedback() : new Feedback();
      foreach (var v in data.variants)
        if (fb.variants.All(f => f.name != v.name)) fb.variants.Add(new VariantFeedback { name = v.name });
      return fb;
    }

    private static void SaveFeedback(Entry e) => File.WriteAllText(e.folder + "/feedback.json", JsonUtility.ToJson(e.fb, true));

    private static string FilePath(Entry e, string f) => f.StartsWith("Assets/") ? f : e.folder + "/" + f;

    private static List<Item> Items(Entry e)
    {
      if (e.items != null) return e.items;
      e.items = new List<Item>();
      for (int i = 0; i < e.data.variants.Length; i++)
      {
        var v = e.data.variants[i];
        var it = new Item { v = v, index = i, title = v.name };
        foreach (var f in v.files ?? Array.Empty<string>())
        {
          string p = FilePath(e, f);
          if (p.EndsWith(".frames~") && Directory.Exists(p)) { it.videos.Add(p); continue; }
          switch (AssetDatabase.LoadMainAssetAtPath(p))
          {
            case Object o when o is Texture2D or GameObject: it.visuals.Add(p); it.visualAssets.Add(o); break;
            case AudioClip c: it.clips.Add(c); break;
            default: it.others.Add(p); break;
          }
        }
        int dash = v.name.IndexOf(" - ", StringComparison.Ordinal);
        if (it.SoundOnly && dash > 0) { it.artist = v.name[..dash]; it.title = v.name[(dash + 3)..]; }
        e.items.Add(it);
      }
      return e.items;
    }

    private static VariantFeedback Fb(Entry e, Variant v) => e.fb.variants.First(f => f.name == v.name);
    private static string Rating(Entry e, Variant v) { string r = Fb(e, v).rating; return Ratings.Any(x => x.label == r) ? r : ""; }
    private static int Done(Entry e) => e.data.variants.Count(v => Rating(e, v) != "");
    private static Color RatingColor(string r) => Ratings.FirstOrDefault(x => x.label == r).color is var c && c.a > 0f ? c : C.Faint;

    private List<Item> Visible(Entry e) => _tab == 0 ? Items(e) : Items(e).Where(i => Rating(e, i.v) == (_tab == 1 ? "" : Tabs[_tab])).ToList();
    private Item SelItem(Entry e) => _sel == null ? null : Items(e).FirstOrDefault(i => i.v.name == _sel);
    private Item FocusItem(Entry e) => _focus == null ? null : Items(e).FirstOrDefault(i => i.v.name == _focus);
    private Item PlayingItem(Entry e) => _audio && (_audio.isPlaying || _audioPaused) ? Items(e).FirstOrDefault(i => i.Clip == _audio.clip) : null;
    private static bool IsList(Entry e) => EditorPrefs.GetBool(Pref + "List." + e.folder, e.kind == Kind.Audio);
    private static string Crumb(Entry e) => e.group != null ? e.group.ToUpperInvariant()
        : "MOCKUP · " + e.kind switch { Kind.Audio => "SOUND", Kind.Image => "IMAGES", Kind.Prefab => "3D", _ => "FILES" };

    /// <summary>Audio descriptions written as "1:46 · CC0 · tag, tag - text": licence and up to 4 tags.</summary>
    private static (string license, string[] tags) Meta(Item it)
    {
      var parts = (it.v.description ?? "").Split(new[] { " · " }, StringSplitOptions.None);
      if (parts.Length < 3) return (null, Array.Empty<string>());
      string tagPart = parts[2].Split(new[] { " - " }, StringSplitOptions.None)[0];
      return (parts[1], tagPart.Split(',').Select(t => t.Trim()).Where(t => t.Length > 0).Take(4).ToArray());
    }

    /// <summary>Next/previous variant in the filtered order; one that was just rated out of the filter continues from its place.</summary>
    private Item Neighbor(Entry e, Item from, int dir, bool wrap = false)
    {
      var list = Visible(e);
      if (list.Count == 0) return null;
      int i = from == null ? -1 : list.IndexOf(from);
      if (i < 0)
        return dir > 0 ? list.FirstOrDefault(x => x.index > (from?.index ?? -1)) : list.LastOrDefault(x => x.index < (from?.index ?? int.MaxValue));
      int j = i + dir;
      if (wrap) j = (j % list.Count + list.Count) % list.Count;
      return j >= 0 && j < list.Count ? list[j] : null;
    }

    private void Go(Item it)
    {
      _sel = it.v.name;
      if (_focus != null) _focus = it.v.name;
      _focusFile = 0;
      if (_videoPath != null) StopClips();   // a video's synced sound ends with it
      _videoPath = null;   // the next video starts from the top
      _scrollToSel = true;
    }

    /// <summary>Leave any text field (text is already saved). Needed before the row set changes, or IMGUI moves the focus to another row.</summary>
    private static void Unfocus()
    {
      GUIUtility.keyboardControl = 0;
      EditorGUIUtility.editingTextField = false;
    }

    private void Rate(Entry e, Item it, string rating, bool advance)
    {
      if (it == null) return;
      Unfocus(); // rating can drop the row out of the active filter
      Fb(e, it.v).rating = rating;
      SaveFeedback(e);
      if (!advance || rating == "") return;
      bool playing = _audio && _audio.isPlaying;
      var next = Neighbor(e, it, 1);
      if (next == null) return;
      Go(next);
      if (playing && next.Clip != null) PlayItem(next);
    }

    private void Select(Entry e)
    {
      _selected = e.folder;
      _focus = _sel = null;
      _scroll = Vector2.zero;
      _pop = Pop.None;
      GUIUtility.keyboardControl = 0;
      StopClips();
    }

    // ── Window ─────────────────────────────────────────────────────────────────

    private void OnGUI()
    {
      var ev = Event.current;
      if (ev.type == EventType.MouseMove) Repaint(); // hover states
      if (ev.type == EventType.Repaint) _sheetDrawn = false;
      var e = Current;
      HandleKeys(e);

      // An open popover takes the mouse: what lies under it must not react; a click elsewhere closes it.
      EventType real = ev.type;
      bool shield = false;
      if (_pop != Pop.None && (ev.isMouse || ev.isScrollWheel))
      {
        if (PopRect().Contains(ev.mousePosition)) shield = true;
        else if (ev.type == EventType.MouseDown && !_popAnchor.Contains(ev.mousePosition)) { _pop = Pop.None; ev.Use(); }
      }
      if (shield) ev.type = EventType.Ignore;

      EditorGUI.DrawRect(new Rect(0f, 0f, position.width, position.height), C.Bg);
      DrawSidebar(new Rect(0f, 0f, SideW, position.height));
      var main = new Rect(SideW, 0f, position.width - SideW, position.height);
      _focusAnimates = false;
      if (e == null)
      {
        GUI.Label(new Rect(main.x + Pad, main.y + 30f, main.width - Pad * 2f, 30f), "No mockups yet", T(22, true));
        GUI.Label(new Rect(main.x + Pad, main.y + 64f, main.width - Pad * 2f, 24f), $"Claude puts them under {Root}/{{Name}}/ (mockup.json + files).", T(15, false, C.Sub));
      }
      else if (FocusItem(e) is { } f) DrawFocus(main, e, f);
      else DrawOverview(main, e);

      if (shield) ev.type = real;
      DrawPopover(e);
    }

    // ── Keyboard ───────────────────────────────────────────────────────────────

    private void HandleKeys(Entry e)
    {
      var ev = Event.current;
      if (ev.type != EventType.KeyDown) return;
      if (EditorGUIUtility.editingTextField)
      {
        // Esc (and Enter in one-line fields) leaves the field and keeps the text; EditorGUI's own Esc would revert it.
        string n = GUI.GetNameOfFocusedControl() ?? "";
        bool single = n == "search" || n.StartsWith("c_") && n != "c_focus";
        if (ev.keyCode == KeyCode.Escape || single && ev.keyCode is KeyCode.Return or KeyCode.KeypadEnter)
        {
          GUIUtility.keyboardControl = 0;
          EditorGUIUtility.editingTextField = false;
          ev.Use();
        }
        return;
      }
      if (_flying || e == null) return;
      if (_pop != Pop.None) { if (ev.keyCode == KeyCode.Escape) { _pop = Pop.None; ev.Use(); } return; }

      var focus = FocusItem(e);
      var sel = focus ?? SelItem(e);
      if (sel == null && ev.keyCode is KeyCode.UpArrow or KeyCode.DownArrow or KeyCode.LeftArrow or KeyCode.RightArrow or KeyCode.Space or KeyCode.Return)
      {
        sel = Visible(e).FirstOrDefault();
        if (sel == null) return;
        Go(sel);
        if (ev.keyCode != KeyCode.Space && ev.keyCode != KeyCode.Return) { ev.Use(); return; }
      }
      bool sound = focus != null ? focus.SoundOnly : e.kind == Kind.Audio && IsList(e); // ←/→ seek, ↑/↓ change song
      bool grid = focus == null && !IsList(e);
      bool playing = _audio && _audio.isPlaying;
      int rate = ev.keyCode switch { KeyCode.Alpha1 or KeyCode.Keypad1 => 0, KeyCode.Alpha2 or KeyCode.Keypad2 => 1, KeyCode.Alpha3 or KeyCode.Keypad3 => 2, _ => -1 };

      void StepTo(int dir, bool wrap)
      {
        var to = Neighbor(e, sel, dir, wrap);
        if (to == null) return;
        Go(to);
        if (playing && to.Clip != null) PlayItem(to);
      }
      void SeekBy(float s)
      {
        var c = _audio && (_audio.isPlaying || _audioPaused) ? _audio.clip : sel?.Clip;
        if (c != null) Seek(c, Position(c) + s);
      }

      if (rate >= 0 && sel != null)
      {
        string label = Ratings[rate].label;
        string r = Rating(e, sel.v) == label ? "" : label;
        Rate(e, sel, r, sel.SoundOnly);
      }
      else switch (ev.keyCode)
      {
        case KeyCode.Alpha0 or KeyCode.Keypad0 when sel != null: Rate(e, sel, "", false); break;
        case KeyCode.Escape when focus != null: _focus = null; _scrollToSel = true; break;
        case KeyCode.Return or KeyCode.KeypadEnter:
          if (focus != null) EditorGUI.FocusTextInControl("c_focus");
          else if (sel != null) { _focus = _sel = sel.v.name; _focusFile = 0; }
          break;
        case KeyCode.Space when focus != null && focus.videos.Count > 0: ToggleVideo(); break;
        case KeyCode.Space when sel?.Clip != null:
          if (IsLoaded(sel.Clip)) TogglePlay(sel.Clip);
          else PlayItem(sel);
          break;
        case KeyCode.Tab when focus != null && FileCount(focus) > 1: _focusFile = (_focusFile + 1) % FileCount(focus); break;
        case KeyCode.UpArrow or KeyCode.DownArrow when focus == null || sound:
          StepTo((ev.keyCode == KeyCode.DownArrow ? 1 : -1) * (grid ? _cols : 1), false);
          break;
        case KeyCode.LeftArrow or KeyCode.RightArrow:
          int d = ev.keyCode == KeyCode.RightArrow ? 1 : -1;
          if (sound || grid && ev.shift) SeekBy(10f * d);
          else StepTo(d, focus != null);
          break;
        default: return;
      }
      ev.Use();
      Repaint();
    }

    // ── Sidebar ────────────────────────────────────────────────────────────────

    private void DrawSidebar(Rect r)
    {
      EditorGUI.DrawRect(r, C.Side);
      EditorGUI.DrawRect(new Rect(r.xMax - 1f, r.y, 1f, r.height), C.Line);
      UI.Rounded(new Rect(20f, 19f, 26f, 26f), C.Accent, 7f);
      GUI.Label(new Rect(20f, 19f, 26f, 26f), "M", T(14, true, Color.white, TextAnchor.MiddleCenter));
      GUI.Label(new Rect(56f, 0f, r.width - 70f, 64f), "Mockup Viewer", T(17, true));
      EditorGUI.DrawRect(new Rect(0f, 63f, r.width, 1f), C.Line);

      var sr = new Rect(16f, 78f, r.width - 32f, 38f);
      bool searching = GUI.GetNameOfFocusedControl() == "search";
      UI.Rounded(sr, C.Card2, 8f);
      UI.Outline(sr, searching ? C.Accent : C.Line2, 1f, 8f);
      var icon = EditorGUIUtility.FindTexture("d_Search Icon");
      if (icon) GUI.DrawTexture(new Rect(sr.x + 11f, sr.center.y - 8f, 16f, 16f), icon);
      var fr = new Rect(sr.x + 26f, sr.y, sr.width - 30f, sr.height);
      GUI.SetNextControlName("search");
      _search = EditorGUI.TextField(fr, _search ?? "", Field);
      if (string.IsNullOrEmpty(_search) && !searching) GUI.Label(new Rect(fr.x + 12f, fr.y, fr.width, fr.height), "Search mockups …", T(14, false, C.Dim));

      // Rows: section headers, collapsible groups, items.
      var shown = _entries.Where(e => string.IsNullOrEmpty(_search) || (e.group + " " + e.name).IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
      var rows = new List<(string head, string badge, string group, Entry e, bool sub)>();
      void Section(string head, List<Entry> list)
      {
        if (list.Count == 0) return;
        rows.Add((head, list.Count.ToString(), null, null, false));
        rows.AddRange(list.Select(e => ((string)null, (string)null, (string)null, e, false)));
      }
      Section("OPEN", shown.Where(e => e.group == null && !e.fb.decided).ToList());
      foreach (var g in shown.Where(e => e.group != null).GroupBy(e => e.group))
      {
        bool open = EditorPrefs.GetBool(Pref + "Group." + g.Key, true) || !string.IsNullOrEmpty(_search);
        rows.Add(($"{g.Key.ToUpperInvariant()} · {g.Sum(e => e.Count)} VARIANTS", g.Count().ToString(), g.Key, null, false));
        if (open) rows.AddRange(g.Select(e => ((string)null, (string)null, (string)null, e, true)));
      }
      Section("DECIDED", shown.Where(e => e.group == null && e.fb.decided).ToList());

      var listR = new Rect(0f, 126f, r.width, r.height - 126f);
      float total = rows.Sum(x => x.head != null ? 38f : 52f) + 16f;
      _sideScroll = GUI.BeginScrollView(listR, _sideScroll, new Rect(0f, 0f, r.width - 14f, total), false, false, GUIStyle.none, GUI.skin.verticalScrollbar);
      float y = 4f, w = r.width - (total > listR.height ? 14f : 0f);
      var cur = Current;
      foreach (var row in rows)
      {
        if (row.head != null)
        {
          var hr = new Rect(20f, y + 12f, w - 40f, 22f);
          float x = hr.x;
          if (row.group != null)
          {
            bool open = EditorPrefs.GetBool(Pref + "Group." + row.group, true);
            Chevron(new Vector2(hr.x + 4f, hr.center.y), open, C.Dim);
            x += 14f;
            if (GUI.Button(hr, GUIContent.none, GUIStyle.none)) EditorPrefs.SetBool(Pref + "Group." + row.group, !open);
            EditorGUIUtility.AddCursorRect(hr, MouseCursor.Link);
          }
          GUI.Label(new Rect(x, hr.y, hr.width - (x - hr.x), hr.height), row.head, T(12, true, C.Dim));
          GUI.Label(hr, row.badge, T(12, true, C.Dim, TextAnchor.MiddleRight));
          y += 38f;
          continue;
        }
        var e = row.e;
        float indent = row.sub ? 14f : 0f;
        var ir = new Rect(10f + indent, y + 2f, w - 20f - indent, 48f);
        bool sel = e == cur, hover = UI.IsHover(ir);
        if (sel || hover) UI.Rounded(ir, sel ? C.Sel : C.Hover, 8f);
        if (sel) UI.Rounded(new Rect(0f, ir.y + 8f, 3f, ir.height - 16f), C.Accent, 1.5f);
        var box = new Rect(ir.x + 10f, ir.center.y - 15f, 30f, 30f);
        UI.Rounded(box, C.Chip, 7f);
        var ki = KindIcon(e.kind);
        if (ki) GUI.DrawTexture(new Rect(box.center.x - 8f, box.center.y - 8f, 16f, 16f), ki);
        float tx = box.xMax + 12f, tw = ir.xMax - tx - 10f;
        GUI.Label(new Rect(tx, ir.y + 6f, tw, 20f), e.name, T(14, true, e.fb.decided ? C.Sub : C.Text));
        int done = Done(e);
        string cnt = e.fb.decided ? $"✓ {done}/{e.Count}" : $"{done}/{e.Count}";
        float cw = T(12).CalcSize(new GUIContent(cnt)).x + 8f;
        GUI.Label(new Rect(tx, ir.y + 27f, cw, 16f), cnt, T(12, false, e.fb.decided ? C.Green : C.Dim));
        Bar(new Rect(tx + cw, ir.y + 33f, tw - cw, 4f), e.Count == 0 ? 0f : done / (float)e.Count, C.Green);
        EditorGUIUtility.AddCursorRect(ir, MouseCursor.Link);
        if (GUI.Button(ir, GUIContent.none, GUIStyle.none)) Select(e);
        y += 52f;
      }
      GUI.EndScrollView();
    }

    private static Texture KindIcon(Kind k) => k switch
    {
      Kind.Audio => AssetPreview.GetMiniTypeThumbnail(typeof(AudioClip)),
      Kind.Image => AssetPreview.GetMiniTypeThumbnail(typeof(Texture2D)),
      Kind.Prefab => EditorGUIUtility.FindTexture("d_Prefab Icon"),
      _ => EditorGUIUtility.FindTexture("d_FolderOpened Icon"),
    };

    // ── Top bar, filters, popovers ─────────────────────────────────────────────

    private void DrawTop(Rect r, Entry e, string crumb, string title, string back)
    {
      EditorGUI.DrawRect(r, C.Top);
      EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), C.Line);
      float x = r.xMax - Pad, by = r.center.y - 20f;

      var gear = new Rect(x - 40f, by, 40f, 40f);
      x = gear.x - 10f;
      if (IconBtn(gear, EditorGUIUtility.FindTexture("d_SettingsIcon"), "Settings")) TogglePop(Pop.Settings, gear);

      string dl = e.fb.decided ? "Decided · reopen" : "Submit decision";
      var db = new Rect(x - TextW(dl, 14) - 36f, by, TextW(dl, 14) + 36f, 40f);
      x = db.x - 10f;
      if (e.fb.decided ? Btn(db, dl, text: C.Green) : Btn(db, dl, C.Green)) { e.fb.decided = !e.fb.decided; SaveFeedback(e); }

      string ol = string.IsNullOrEmpty(e.fb.overall) ? "Overall comment" : "Overall comment  •";
      var ob = new Rect(x - TextW(ol, 14) - 36f, by, TextW(ol, 14) + 36f, 40f);
      x = ob.x - 10f;
      if (Btn(ob, ol, on: _pop == Pop.Overall)) TogglePop(Pop.Overall, ob);

      if (back != null)
      {
        string bl = "← " + back;
        var bb = new Rect(x - TextW(bl, 14) - 76f, by, TextW(bl, 14) + 76f, 40f);
        x = bb.x - 10f;
        if (Btn(bb, bl + "        ")) { _focus = null; _scrollToSel = true; }
        Key(new Rect(bb.xMax - 46f, bb.center.y - 10f, 32f, 20f), "Esc");
      }

      int done = Done(e);
      var pb = new Rect(x - 180f - 10f, r.center.y - 3f, 180f, 6f);
      Bar(pb, e.Count == 0 ? 0f : done / (float)e.Count, C.Green);
      string pt = $"{done} / {e.Count} rated";
      float pw = TextW(pt, 14);
      GUI.Label(new Rect(pb.x - pw - 12f, r.y, pw, r.height), pt, T(14, false, C.Sub));

      float left = r.x + Pad, maxW = pb.x - pw - 40f - left;
      GUI.Label(new Rect(left, r.y + 15f, maxW, 18f), crumb, T(12, true, C.Dim));
      GUI.Label(new Rect(left, r.y + 33f, maxW, 30f), title, T(22, true));
    }

    private void TogglePop(Pop p, Rect anchor)
    {
      _pop = _pop == p ? Pop.None : p;
      _popAnchor = anchor;
    }

    private Rect PopRect() => _pop == Pop.Overall
        ? new Rect(_popAnchor.xMax - 560f, _popAnchor.yMax + 8f, 560f, 320f)
        : new Rect(_popAnchor.xMax - 420f, _popAnchor.yMax + 8f, 420f, 360f);

    private void DrawPopover(Entry e)
    {
      if (_pop == Pop.None || e == null) return;
      var r = PopRect();
      UI.Rounded(new Rect(r.x - 2f, r.y + 2f, r.width + 4f, r.height + 6f), new Color(0f, 0f, 0f, 0.4f), 14f);
      UI.Rounded(r, C.Card2, 12f);
      UI.Outline(r, C.Line2, 1f, 12f);
      GUILayout.BeginArea(new Rect(r.x + 20f, r.y + 18f, r.width - 40f, r.height - 36f));
      if (_pop == Pop.Overall)
      {
        GUILayout.Label("Overall comment", T(16, true));
        GUILayout.Space(4f);
        GUILayout.Label("Applies to the whole mockup, not to one variant.", T(13, false, C.Dim));
        GUILayout.Space(10f);
        var ta = GUILayoutUtility.GetRect(1f, 200f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
        string n = TextBox(ta, e.fb.overall, "c_overall", "What applies to all variants?");
        if (n != e.fb.overall) { e.fb.overall = n; SaveFeedback(e); }
      }
      else
      {
        GUILayout.Label("Settings", T(16, true));
        GUILayout.Space(12f);
        float lw = EditorGUIUtility.labelWidth;
        EditorGUIUtility.labelWidth = 150f;
        EditorGUI.BeginChangeCheck();
        if (e.data.loop > 0f) EditorGUILayout.LabelField("Loop (s)", $"{Loop:0.0}  (from mockup.json)");
        else _loop = EditorGUILayout.Slider("Loop (s)", _loop, 0.5f, 10f);
        if (EditorGUI.EndChangeCheck()) ClearThumbs();
        SetVolume(EditorGUILayout.Slider("Volume", Volume * 100f, 0f, 100f) / 100f);
        var refs = AssetDatabase.FindAssets("t:Prefab", new[] { ReferenceFolder }).Select(AssetDatabase.GUIDToAssetPath).OrderBy(p => p).Prepend(DefaultReference).ToList();
        int cur = refs.IndexOf(ReferencePath) + 1;
        int next = EditorGUILayout.Popup("Size reference", cur, new[] { "None" }.Concat(refs.Select(Path.GetFileNameWithoutExtension)).ToArray());
        if (next != cur)
        {
          ReferencePath = next == 0 ? "" : refs[next - 1];
          _stage?.SetReference(ReferencePath);
          ClearThumbs();
        }
        EditorGUIUtility.labelWidth = lw;
        GUILayout.Space(8f);
        GUILayout.Label("3D big view: hold RMB + WASD/QE to fly (Shift fast, wheel = speed), LMB drag = orbit, MMB = pan, wheel = zoom, double click = reset view. Scripts only run in Play Mode (\"Spawn in game\").", T(12, false, C.Dim, TextAnchor.UpperLeft, true));
        GUILayout.FlexibleSpace();
        GUILayout.BeginHorizontal();
        if (Btn(GUILayoutUtility.GetRect(1f, 36f, GUILayout.ExpandWidth(true)), "Reload")) { AssetDatabase.Refresh(); ClearThumbs(); Reload(); }
        GUILayout.Space(8f);
        if (Btn(GUILayoutUtility.GetRect(1f, 36f, GUILayout.ExpandWidth(true)), "Delete mockup", text: C.Red) &&
            EditorUtility.DisplayDialog("Delete mockup", $"Delete {e.folder} completely?", "Delete", "Cancel"))
        {
          StopClips();
          _pop = Pop.None;
          AssetDatabase.DeleteAsset(e.folder);
          Reload();
          GUIUtility.ExitGUI();
        }
        GUILayout.EndHorizontal();
      }
      GUILayout.EndArea();
    }

    private void DrawFilters(Rect r, Entry e, bool list)
    {
      EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), C.H(0x222429));
      float x = r.x + Pad;
      for (int i = 0; i < Tabs.Length; i++)
      {
        int n = i == 0 ? e.Count : e.data.variants.Count(v => Rating(e, v) == (i == 1 ? "" : Tabs[i]));
        string cnt = n.ToString();
        float lw = TextW(Tabs[i], 15, true), cw = TextW(cnt, 12, true) + 14f, dot = i == 0 ? 0f : 17f;
        var tr = new Rect(x, r.center.y - 18f, 14f + dot + lw + 8f + cw + 12f, 36f);
        bool on = _tab == i;
        if (on || UI.IsHover(tr)) UI.Rounded(tr, on ? C.H(0x262A35) : C.Hover, 8f);
        float cx = tr.x + 14f;
        if (i > 0) { UI.Rounded(new Rect(cx, tr.center.y - 4.5f, 9f, 9f), i == 1 ? C.Faint : Ratings[i - 2].color, 3f); cx += dot; }
        GUI.Label(new Rect(cx, tr.y, lw, tr.height), Tabs[i], T(15, true, on ? Color.white : C.Sub));
        var pr = new Rect(cx + lw + 8f, tr.center.y - 10f, cw, 20f);
        UI.Rounded(pr, C.H(0x2C2F36), 6f);
        GUI.Label(pr, cnt, T(12, true, C.H(0xC8CCD2), TextAnchor.MiddleCenter));
        EditorGUIUtility.AddCursorRect(tr, MouseCursor.Link);
        if (GUI.Button(tr, GUIContent.none, GUIStyle.none)) { _tab = i; _scroll = Vector2.zero; Unfocus(); }
        x = tr.xMax + 6f;
      }

      float rx = r.xMax - Pad;
      foreach (var (label, isList) in new[] { ("List", true), ("Grid", false) })
      {
        var b = new Rect(rx - TextW(label, 15, true) - 28f, r.center.y - 18f, TextW(label, 15, true) + 28f, 36f);
        rx = b.x - 6f;
        bool on = list == isList;
        if (on || UI.IsHover(b)) UI.Rounded(b, on ? C.H(0x262A35) : C.Hover, 8f);
        GUI.Label(b, label, T(15, true, on ? Color.white : C.Sub, TextAnchor.MiddleCenter));
        EditorGUIUtility.AddCursorRect(b, MouseCursor.Link);
        if (GUI.Button(b, GUIContent.none, GUIStyle.none)) { EditorPrefs.SetBool(Pref + "List." + e.folder, isList); _scrollToSel = true; }
      }
      if (!list)
      {
        var sl = new Rect(rx - 20f - 160f, r.center.y - 10f, 160f, 20f);
        float size = EditorPrefs.GetFloat(Pref + "CardSize", 0.35f);
        float ns = Slider(sl, size, 0f, 1f);
        if (!Mathf.Approximately(ns, size)) EditorPrefs.SetFloat(Pref + "CardSize", ns);
        GUI.Label(new Rect(sl.x - 60f, r.y, 52f, r.height), "Size", T(14, false, C.Sub, TextAnchor.MiddleRight));
      }
    }

    // ── Overview: list or grid, player bar, key hints ──────────────────────────

    private void DrawOverview(Rect r, Entry e)
    {
      bool list = IsList(e);
      var items = Items(e);
      bool audio = items.Any(i => i.Clip != null);
      DrawTop(new Rect(r.x, r.y, r.width, TopH), e, Crumb(e), e.name, null);
      DrawFilters(new Rect(r.x, r.y + TopH, r.width, FilterH), e, list);
      float bottom = KeysH + (audio ? PlayerH : 0f);
      var area = new Rect(r.x, r.y + TopH + FilterH, r.width, r.height - TopH - FilterH - bottom);
      var vis = Visible(e);
      if (audio) DrawPlayerBar(new Rect(r.x, area.yMax, r.width, PlayerH), e);
      DrawKeys(new Rect(r.x, r.yMax - KeysH, r.width, KeysH), list
          ? audio && e.kind == Kind.Audio
              ? new[] { ("Space", "Play/Pause"), ("↑ ↓", "change song"), ("← →", "±10 s"), ("1 2 3", "rate + next song"), ("0", "clear rating"), ("Enter", "big view") }
              : new[] { ("↑ ↓", "select"), ("1 2 3", "rate"), ("0", "clear rating"), ("Enter", "big view"), ("Double click", "big view") }
          : new[] { ("Arrow keys", "select"), ("1 2 3", "rate"), ("0", "clear rating"), ("Enter", "big view"), ("Click image", "big view"), audio ? ("Space", "Play/Pause") : ("", "") });

      float w = area.width - Pad * 2f - 14f;
      string info = Info(e);
      var infoStyle = T(15, false, C.Sub, TextAnchor.UpperLeft, true);
      float infoH = info == null ? 0f : infoStyle.CalcHeight(new GUIContent(info), w) + 18f;
      float top = 16f + infoH;
      bool soundRows = e.kind == Kind.Audio;
      float rowH = soundRows ? 62f : 132f, headH = 40f;
      var (cols, cardW, thumbH, cardH) = GridLayout(e, w);
      _cols = list ? 1 : cols;
      float contentH = list ? top + headH + vis.Count * rowH + 24f : top + Mathf.CeilToInt(vis.Count / (float)cols) * (cardH + Gap) + 24f;

      int si = vis.FindIndex(i => i.v.name == _sel);
      if (_scrollToSel && si >= 0)
      {
        float y0 = list ? top + headH + si * rowH : top + si / cols * (cardH + Gap), y1 = y0 + (list ? rowH : cardH);
        if (y0 < _scroll.y + (list ? headH : 0f)) _scroll.y = y0 - 12f - (list ? headH : 0f);
        else if (y1 > _scroll.y + area.height) _scroll.y = y1 - area.height + 12f;
      }
      _scrollToSel = false;

      _scroll = GUI.BeginScrollView(area, _scroll, new Rect(0f, 0f, area.width - 14f, contentH), false, false, GUIStyle.none, GUI.skin.verticalScrollbar);
      if (info != null) GUI.Label(new Rect(Pad, 16f, w, infoH - 18f), info, infoStyle);
      float viewTop = _scroll.y, viewBottom = _scroll.y + area.height;
      // IMGUI keeps keyboard focus by control id: skipping rows while a comment is edited would shift the ids on scroll
      // and hand the typed text to another row's field. So draw every row while editing.
      bool cull = !EditorGUIUtility.editingTextField;
      if (vis.Count == 0)
        GUI.Label(new Rect(Pad, top + 20f, w, 30f), "No variants in this filter.", T(15, false, C.Dim));
      else if (list)
      {
        if (soundRows) SoundHeader(new Rect(Pad, top, w, headH), w);
        else ImageHeader(new Rect(Pad, top, w, headH));
        for (int i = 0; i < vis.Count; i++)
        {
          var rr = new Rect(Pad, top + headH + i * rowH, w, rowH);
          if (cull && (rr.yMax < viewTop || rr.y > viewBottom)) continue;
          if (soundRows) SoundRow(rr, e, vis[i]);
          else ImageRow(rr, e, vis[i]);
        }
      }
      else
        for (int i = 0; i < vis.Count; i++)
        {
          var cr = new Rect(Pad + i % cols * (cardW + Gap), top + i / cols * (cardH + Gap), cardW, cardH);
          if (cull && (cr.yMax < viewTop || cr.y > viewBottom)) continue;
          Card(cr, thumbH, e, vis[i]);
        }
      GUI.EndScrollView();
    }

    private static string Info(Entry e)
    {
      string d = e.data.description, q = e.data.question;
      if (string.IsNullOrEmpty(d) && string.IsNullOrEmpty(q)) return null;
      return string.IsNullOrEmpty(q) ? d : string.IsNullOrEmpty(d) ? $"<b><color=#ECECEE>{q}</color></b>" : $"{d}\n<b><color=#ECECEE>{q}</color></b>";
    }

    private static (int cols, float cardW, float thumbH, float cardH) GridLayout(Entry e, float w)
    {
      float minW = Mathf.Lerp(300f, 1100f, EditorPrefs.GetFloat(Pref + "CardSize", 0.35f));
      int cols = Mathf.Max(1, Mathf.FloorToInt((w + Gap) / (minW + Gap)));
      float cardW = (w - Gap * (cols - 1)) / cols;
      float thumbH = e.kind == Kind.Audio ? 120f : cardW * 9f / 16f;
      return (cols, cardW, thumbH, thumbH + 198f);
    }

    /// <summary>Row/card click: select (keyboard leaves any text field), double click or a click in <paramref name="focusZone"/> = big view.
    /// Called after the inner controls, which already used their own clicks.</summary>
    private void ClickSelect(Rect r, Item it, Rect? focusZone = null)
    {
      var ev = Event.current;
      if (ev.type != EventType.MouseDown || ev.button != 0 || !r.Contains(ev.mousePosition)) return;
      _sel = it.v.name;
      GUIUtility.keyboardControl = 0;
      if (ev.clickCount == 2 || focusZone?.Contains(ev.mousePosition) == true) { _focus = it.v.name; _focusFile = 0; }
      ev.Use();
    }

    private const float NumW = 44f, PlayW = 48f, TitleW = 340f, LenW = 64f, SegW = 360f, NoteW = 320f, ColGap = 16f;

    private static (float tags, float wave) SoundFlex(float w)
    {
      float flex = Mathf.Max(0f, w - 24f - (NumW + PlayW + TitleW + LenW + SegW + NoteW + ColGap * 7f));
      float tags = flex < 420f ? 0f : flex * 0.38f;
      return (tags, flex - tags);
    }

    private static void SoundHeader(Rect r, float w)
    {
      var (tags, wave) = SoundFlex(w);
      float x = r.x + 12f;
      var s = T(12, true, C.Dim);
      void Col(string label, float width, TextAnchor a = TextAnchor.MiddleLeft) { GUI.Label(new Rect(x, r.y, width, r.height), label, a == TextAnchor.MiddleLeft ? s : T(12, true, C.Dim, a)); x += width + ColGap; }
      Col("#", NumW, TextAnchor.MiddleRight); Col("", PlayW); Col("TITEL", TitleW);
      if (tags > 0f) Col("MOOD", tags); else x -= ColGap;
      Col("WAVEFORM", wave); Col("LENGTH", LenW); Col("RATING", SegW); Col("COMMENT", NoteW);
      EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), C.Line);
    }

    private void SoundRow(Rect r, Entry e, Item it)
    {
      var c = it.Clip;
      bool sel = _sel == it.v.name, loaded = c != null && IsLoaded(c);
      if (loaded || sel || UI.IsHover(r)) UI.Rounded(r, loaded ? C.Sel : sel ? C.H(0x1E1F24) : C.H(0x18191D), 9f);
      if (sel && !loaded) UI.Outline(r, C.Line2, 1f, 9f);
      if (loaded) UI.Rounded(new Rect(r.x, r.y + 6f, 3f, r.height - 12f), C.Accent, 1.5f);
      EditorGUI.DrawRect(new Rect(r.x + 8f, r.yMax - 1f, r.width - 16f, 1f), C.H(0x1F2025));

      var (tagsW, waveW) = SoundFlex(r.width);
      float x = r.x + 12f, cy = r.center.y;
      GUI.Label(new Rect(x, r.y, NumW, r.height), (it.index + 1).ToString(), T(14, false, C.Faint, TextAnchor.MiddleRight));
      x += NumW + ColGap;
      if (c != null && Circle(new Rect(x + 5f, cy - 19f, 38f, 38f), IsPlaying(c) ? Glyph.Pause : Glyph.Play, loaded ? C.Accent : C.H(0x26282E), C.Text))
      {
        _sel = it.v.name;
        if (loaded) TogglePlay(c); else PlayItem(it);
      }
      x += PlayW + ColGap;
      var (license, tags) = Meta(it);
      // a video or other file next to the sound (e.g. the clip the sound was laid on): open it right from the row
      float titleW = it.others.Count > 0 ? TitleW - 92f : TitleW;
      if (it.others.Count > 0 && Btn(new Rect(x + TitleW - 84f, cy - 16f, 84f, 32f), Path.GetExtension(it.others[0]).TrimStart('.').ToUpperInvariant() + " ↗", size: 13, tip: Path.GetFileName(it.others[0]) + " · open externally"))
        EditorUtility.OpenWithDefaultApp(Path.GetFullPath(it.others[0]));
      GUI.Label(new Rect(x, r.y + 11f, titleW, 22f), it.title, T(15, true, loaded ? Color.white : C.Text));
      GUI.Label(new Rect(x, r.y + 33f, titleW, 18f), string.Join(" · ", new[] { it.artist, license }.Where(s => !string.IsNullOrEmpty(s))), T(13, false, C.Dim));
      x += TitleW + ColGap;
      if (tagsW > 0f) { Chips(new Rect(x, cy - 12f, tagsW, 24f), tags); x += tagsW + ColGap; }
      if (c != null)
      {
        var wr = new Rect(x, cy - 20f, waveW, 40f);
        Wave(wr, c, Progress(c), C.Accent);
        if (WaveSeek(wr, c, true)) _sel = it.v.name;
      }
      x += waveW + ColGap;
      GUI.Label(new Rect(x, r.y, LenW, r.height), c != null ? Clock(c.length) : "", T(14, false, C.Sub));
      x += LenW + ColGap;
      RatingSeg(new Rect(x, cy - 17f, SegW, 34f), e, it);
      x += SegW + ColGap;
      CommentField(new Rect(x, cy - 18f, NoteW, 36f), e, it);
      ClickSelect(r, it);
    }

    private static void ImageHeader(Rect r)
    {
      var s = T(12, true, C.Dim);
      GUI.Label(new Rect(r.x + 12f, r.y, NumW, r.height), "#", T(12, true, C.Dim, TextAnchor.MiddleRight));
      GUI.Label(new Rect(r.x + 12f + NumW + 20f, r.y, 230f, r.height), "PREVIEW", s);
      GUI.Label(new Rect(r.x + 12f + NumW + 270f, r.y, 300f, r.height), "VARIANT", s);
      GUI.Label(new Rect(r.xMax - 12f - 380f - 20f - 380f, r.y, 380f, r.height), "RATING", s);
      GUI.Label(new Rect(r.xMax - 12f - 380f, r.y, 380f, r.height), "COMMENT", s);
      EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), C.Line);
    }

    private void ImageRow(Rect r, Entry e, Item it)
    {
      bool sel = _sel == it.v.name;
      if (sel || UI.IsHover(r)) UI.Rounded(r, sel ? C.Sel : C.H(0x18191D), 9f);
      if (sel) UI.Rounded(new Rect(r.x, r.y + 8f, 3f, r.height - 16f), C.Accent, 1.5f);
      EditorGUI.DrawRect(new Rect(r.x + 8f, r.yMax - 1f, r.width - 16f, 1f), C.H(0x1F2025));
      float x = r.x + 12f;
      GUI.Label(new Rect(x, r.y, NumW, r.height), (it.index + 1).ToString(), T(14, false, C.Faint, TextAnchor.MiddleRight));
      x += NumW + 20f;
      var th = new Rect(x, r.center.y - 59f, 230f, 118f);
      Thumb(th, it, 8f);
      x += 230f + 20f;
      float textW = r.xMax - 12f - 380f - 20f - 380f - 20f - x;
      GUI.Label(new Rect(x, r.y + 24f, textW, 24f), it.title, T(17, true));
      GUI.Label(new Rect(x, r.y + 52f, textW, 60f), it.v.description ?? "", T(14, false, C.Sub, TextAnchor.UpperLeft, true));
      RatingSeg(new Rect(r.xMax - 12f - 380f - 20f - 380f, r.center.y - 19f, 380f, 38f), e, it);
      CommentField(new Rect(r.xMax - 12f - 380f, r.center.y - 18f, 380f, 36f), e, it);
      ClickSelect(r, it, th);
    }

    private void Card(Rect r, float thumbH, Entry e, Item it)
    {
      bool sel = _sel == it.v.name;
      UI.Rounded(r, C.Card, 12f);
      var thumb = new Rect(r.x + 1f, r.y + 1f, r.width - 2f, thumbH);
      if (it.SoundOnly)
      {
        var c = it.Clip;
        UI.Rounded(thumb, C.Dark, 11f);
        bool loaded = IsLoaded(c);
        if (Circle(new Rect(thumb.x + 20f, thumb.center.y - 28f, 56f, 56f), IsPlaying(c) ? Glyph.Pause : Glyph.Play, loaded ? C.Accent : C.H(0x26282E), C.Text))
        {
          _sel = it.v.name;
          if (loaded) TogglePlay(c); else PlayItem(it);
        }
        var wr = new Rect(thumb.x + 96f, thumb.center.y - 24f, thumb.width - 116f, 48f);
        Wave(wr, c, Progress(c), C.Accent);
        if (WaveSeek(wr, c, true)) _sel = it.v.name;
        GUI.Label(new Rect(thumb.xMax - 90f, thumb.y + 8f, 80f, 18f), Clock(c.length), T(13, false, C.Sub, TextAnchor.MiddleRight));
      }
      else Thumb(thumb, it, 11f);
      string rating = Rating(e, it.v);
      if (rating != "") EditorGUI.DrawRect(new Rect(thumb.x, thumb.yMax - 4f, thumb.width, 4f), RatingColor(rating));

      float bx = r.x + 16f, bw = r.width - 32f, y = thumb.yMax + 14f;
      GUI.Label(new Rect(bx, y, bw, 24f), it.title, T(17, true));
      y += 30f;
      GUI.Label(new Rect(bx, y, bw, 36f), it.SoundOnly ? string.Join(" · ", new[] { it.artist, Meta(it).license }.Where(s => !string.IsNullOrEmpty(s))) : it.v.description ?? "",
                T(14, false, C.Sub, TextAnchor.UpperLeft, true));
      y += 50f;
      RatingSeg(new Rect(bx, y, bw, 38f), e, it);
      y += 48f;
      CommentField(new Rect(bx, y, bw, 34f), e, it, "Add comment …");
      UI.Outline(r, sel ? C.Accent : C.Line, sel ? 2f : 1f, 12f);
      ClickSelect(r, it, it.SoundOnly ? null : thumb);
      EditorGUIUtility.AddCursorRect(thumb, it.SoundOnly ? MouseCursor.Arrow : MouseCursor.Zoom);
    }

    /// <summary>First picture / prefab render of a variant, fit into <paramref name="r"/> on a dark plate, file count badge.</summary>
    private void Thumb(Rect r, Item it, float radius)
    {
      UI.Rounded(r, C.Dark, radius);
      var inner = new Rect(r.x + 1f, r.y + 1f, r.width - 2f, r.height - 2f);
      if (it.videos.Count > 0)
      {
        if (VideoThumb(it.videos[0]) is { } vt) GUI.DrawTexture(inner, vt, ScaleMode.ScaleToFit);
        Badge(new Rect(r.x + 10f, r.y + 10f, 58f, 22f), "VIDEO");
      }
      else switch (it.visualAssets.FirstOrDefault())
      {
        case Texture2D tex: DrawImageFit(inner, tex); break;
        case GameObject go:
          var t = PrefabThumb(it.visuals[0], go);
          if (t != null) GUI.DrawTexture(inner, t, ScaleMode.ScaleToFit);
          Badge(new Rect(r.x + 10f, r.y + 10f, 34f, 22f), "3D");
          break;
        default:
          GUI.Label(r, it.others.Count > 0 ? "File – open externally" : "Empty", T(13, false, C.Dim, TextAnchor.MiddleCenter));
          break;
      }
      int files = it.visuals.Count + it.videos.Count + it.others.Count;
      if (files > 1)
      {
        string s = $"{files} files";
        Badge(new Rect(r.xMax - TextW(s, 12) - 28f, r.y + 10f, TextW(s, 12) + 18f, 22f), s);
      }
    }

    // ── Player bar ─────────────────────────────────────────────────────────────

    private void DrawPlayerBar(Rect r, Entry e)
    {
      EditorGUI.DrawRect(r, C.Top);
      EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), C.Line);
      var it = PlayingItem(e) ?? SelItem(e) ?? Items(e).FirstOrDefault(i => i.Clip != null);
      if (it?.Clip == null) return;
      var c = it.Clip;

      var cover = new Rect(r.x + Pad, r.center.y - 30f, 60f, 60f);
      UI.Rounded(cover, new Color(C.Accent.r, C.Accent.g, C.Accent.b, 0.3f), 10f);
      var ki = KindIcon(Kind.Audio);
      if (ki) GUI.DrawTexture(new Rect(cover.center.x - 12f, cover.center.y - 12f, 24f, 24f), ki);
      GUI.Label(new Rect(cover.xMax + 14f, r.center.y - 22f, 380f, 24f), it.title, T(17, true));
      int pos = Visible(e).IndexOf(it);
      string where = pos >= 0 ? $"Song {pos + 1} / {Visible(e).Count}" : $"Song {it.index + 1}";
      GUI.Label(new Rect(cover.xMax + 14f, r.center.y + 4f, 380f, 20f), string.Join(" · ", new[] { it.artist, Meta(it).license, where }.Where(s => !string.IsNullOrEmpty(s))), T(13, false, C.Dim));

      // Right: auto-next, loop, volume.
      float rx = r.xMax - Pad;
      var vol = new Rect(rx - 34f - 140f, r.center.y - 10f, 140f, 20f);
      GUI.Label(new Rect(rx - 30f, r.y, 30f, r.height), Mathf.RoundToInt(Volume * 100f).ToString(), T(14, false, C.Sub, TextAnchor.MiddleRight));
      SetVolume(Slider(vol, Volume, 0f, 1f));
      GUI.Label(new Rect(vol.x - 74f, r.y, 64f, r.height), "Volume", T(13, false, C.Dim, TextAnchor.MiddleRight));
      var loop = new Rect(vol.x - 84f - 86f, r.center.y - 18f, 86f, 36f);
      if (Btn(loop, "Loop", on: _loopAudio, size: 14)) { _loopAudio = !_loopAudio; EditorPrefs.SetBool(Pref + "LoopAudio", _loopAudio); if (_audio) _audio.loop = _loopAudio; }
      var auto = new Rect(loop.x - 10f - 124f, r.center.y - 18f, 124f, 36f);
      if (Btn(auto, "Auto-next", on: _autoNext, size: 14, tip: "Play the next song when one ends")) { _autoNext = !_autoNext; EditorPrefs.SetBool(Pref + "AutoNext", _autoNext); }

      // Centre: transport + seek.
      float cl = cover.xMax + 14f + 400f, cr = auto.x - 40f, cx = (cl + cr) * 0.5f;
      Transport(new Vector2(cx, r.y + 34f), e, it, 40f, 52f);
      var seek = new Rect(cl + 50f, r.y + 66f, cr - cl - 100f, 26f);
      GUI.Label(new Rect(seek.x - 50f, seek.y, 44f, seek.height), Clock(Position(c)), T(13, false, C.Dim, TextAnchor.MiddleRight));
      GUI.Label(new Rect(seek.xMax + 6f, seek.y, 44f, seek.height), Clock(c.length), T(13, false, C.Dim));
      Wave(seek, c, Progress(c), C.Accent);
      WaveSeek(seek, c, false);
    }

    /// <summary>prev · -10 · play/pause · +10 · next, centred on <paramref name="center"/>.</summary>
    private void Transport(Vector2 center, Entry e, Item it, float small, float big)
    {
      var c = it.Clip;
      float gap = small * 0.35f, total = small * 4f + big + gap * 4f, x = center.x - total * 0.5f;
      Rect Next(float size) { var b = new Rect(x, center.y - size * 0.5f, size, size); x += size + gap; return b; }
      if (Circle(Next(small), Glyph.Prev, C.Card2, C.Sub, "Previous song") && Neighbor(e, it, -1) is { } prev) { Go(prev); PlayItem(prev); }
      if (CircleText(Next(small), "-10")) Seek(c, Position(c) - 10f);
      if (Circle(Next(big), IsPlaying(c) ? Glyph.Pause : Glyph.Play, C.Text, C.Bg)) { if (IsLoaded(c)) TogglePlay(c); else PlayItem(it); }
      if (CircleText(Next(small), "+10")) Seek(c, Position(c) + 10f);
      if (Circle(Next(small), Glyph.Next, C.Card2, C.Sub, "Next song") && Neighbor(e, it, 1) is { } next) { Go(next); PlayItem(next); }
    }

    private static void DrawKeys(Rect r, (string keys, string label)[] hints)
    {
      EditorGUI.DrawRect(r, C.Bg);
      EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), C.H(0x1F2025));
      float x = r.x + Pad;
      foreach (var (keys, label) in hints)
      {
        if (string.IsNullOrEmpty(keys)) continue;
        foreach (var k in keys.Split(' '))
        {
          float kw = TextW(k, 12, true) + 12f;
          Key(new Rect(x, r.center.y - 10f, kw, 20f), k);
          x += kw + 4f;
        }
        float lw = TextW(label, 13);
        GUI.Label(new Rect(x + 4f, r.y, lw, r.height), label, T(13, false, C.Dim));
        x += lw + 30f;
      }
    }

    // ── Focus: one variant big, filmstrip / song strip, rating panel ───────────

    private void DrawFocus(Rect r, Entry e, Item it)
    {
      var items = Visible(e).Contains(it) ? Visible(e) : Items(e);
      int idx = items.IndexOf(it), n = items.Count;
      // IMGUI keeps a focused TextArea's buffer across variants → drop focus on switch, or the old comment bleeds over.
      string focusKey = e.folder + "/" + it.v.name;
      if (_lastFocusKey != focusKey) { _lastFocusKey = focusKey; GUIUtility.keyboardControl = 0; }

      string unit = it.SoundOnly ? "SONG" : "VARIANT";
      DrawTop(new Rect(r.x, r.y, r.width, TopH), e, $"{(e.group != null ? e.group.ToUpperInvariant() + " › " + e.name.ToUpperInvariant() : e.name.ToUpperInvariant())} › {unit} {idx + 1} / {n}",
              it.title, IsList(e) ? "Back to list" : "Back to grid");
      var body = new Rect(r.x, r.y + TopH, r.width, r.height - TopH);
      var panel = new Rect(body.xMax - PanelW, body.y, PanelW, body.height);
      var stage = new Rect(body.x + 24f, body.y + 18f, body.width - PanelW - 48f, body.height - 18f);
      var view = new Rect(stage.x, stage.y, stage.width, stage.height - StripH);
      var strip = new Rect(stage.x, view.yMax + 14f, stage.width, StripH - 30f);

      if (it.videos.Count > 0 && _focusFile >= it.visuals.Count) DrawVideoStage(view, e, it, n);
      else if (it.visuals.Count > 0) DrawVisualStage(view, e, it, n);
      else if (it.Clip != null) DrawSoundStage(view, e, it);
      else
      {
        UI.Rounded(view, C.Dark, 12f);
        GUI.Label(view, "Files only – open externally on the right.", T(15, false, C.Dim, TextAnchor.MiddleCenter));
      }
      DrawStrip(strip, e, items, idx);
      DrawPanel(panel, e, it, idx, n);
    }

    // ── Video (frame folders) ──────────────────────────────────────────────────

    private (string[] frames, float fps) Video(string path)
    {
      if (_videos.TryGetValue(path, out var v)) return v;
      var frames = Directory.GetFiles(path, "*.jpg").OrderBy(f => f, StringComparer.Ordinal).ToArray();
      string fpsFile = Path.Combine(path, "fps.txt");
      float fps = File.Exists(fpsFile) && float.TryParse(File.ReadAllText(fpsFile).Trim(), System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var f) && f > 0f ? f : 30f;
      return _videos[path] = (frames, fps);
    }

    private float VideoTime(float length) =>
      _videoPaused ? _videoPausedAt : (float)((EditorApplication.timeSinceStartup - _videoT0) % Math.Max(length, 0.01f));

    private void ToggleVideo()
    {
      if (_videoPath == null) return;
      var (frames, fps) = Video(_videoPath);
      if (!_videoPaused) _videoPausedAt = VideoTime(frames.Length / fps);
      else _videoT0 = EditorApplication.timeSinceStartup - _videoPausedAt;
      _videoPaused = !_videoPaused;
    }

    private void SeekVideo(float t)
    {
      _videoPausedAt = t;
      _videoT0 = EditorApplication.timeSinceStartup - t;
    }

    /// <summary>The variant's sound follows the video clock: plays, pauses and seeks with it (re-synced past 0.12 s drift).</summary>
    private void SyncVideoSound(AudioClip clip, float t)
    {
      var a = Audio;
      bool mine = a.clip == clip;
      if (_videoPaused || t >= clip.length - 0.05f)
      {
        if (mine && a.isPlaying) { a.Pause(); _audioPaused = true; }
        return;
      }
      if (!mine || !a.isPlaying)
      {
        if (!mine) { a.Stop(); a.clip = clip; }
        a.Play(); _audioPaused = false;
        a.time = t;
      }
      else if (Mathf.Abs(a.time - t) > 0.12f) a.time = t;
    }

    /// <summary>First frame of a video, loaded once.</summary>
    private Texture2D VideoThumb(string path)
    {
      string key = path + "#thumb";
      if (_thumbs.TryGetValue(key, out var tex) && tex != null) return tex;
      var frames = Video(path).frames;
      if (frames.Length == 0) return null;
      tex = new Texture2D(2, 2) { hideFlags = HideFlags.HideAndDontSave };
      tex.LoadImage(File.ReadAllBytes(frames[0]));
      return _thumbs[key] = tex;
    }

    /// <summary>A video as a looping frame player: play/pause (Space), restart, a seek bar with the time in seconds.</summary>
    private void DrawVideoStage(Rect r, Entry e, Item it, int n)
    {
      string path = it.videos[0];
      if (_videoPath != path) { _videoPath = path; _videoFrame = -1; _videoPaused = false; SeekVideo(0f); }
      var (frames, fps) = Video(path);
      float length = frames.Length / fps, t = VideoTime(length);
      _sheetDrawn |= !_videoPaused;   // keeps the window repainting while it plays
      if (it.Clip != null && Event.current.type == EventType.Repaint) SyncVideoSound(it.Clip, t);

      var row = new Rect(r.x, r.y, r.width, 36f);
      float rx = row.xMax;
      Rect RightBtn(string label) { var b = new Rect(rx - TextW(label, 14) - 32f, row.y, TextW(label, 14) + 32f, 36f); rx = b.x - 8f; return b; }
      foreach (var p in it.others.Where(o => o.EndsWith(".mp4")))
        if (Btn(RightBtn("Open MP4"), "Open MP4")) EditorUtility.OpenWithDefaultApp(Path.GetFullPath(p));
      if (Btn(RightBtn("Restart"), "Restart")) { SeekVideo(0f); _videoPaused = false; }
      string pl = _videoPaused ? "Play" : "Pause";
      if (Btn(RightBtn(pl), pl, on: !_videoPaused, tip: "Space")) ToggleVideo();
      float tx = FileTabs(row, it);
      GUI.Label(new Rect(tx, row.y, rx - tx, 36f), $"{t:0.0} / {length:0.0} s", T(16, true, C.Text));

      var view = new Rect(r.x, row.yMax + 12f, r.width, r.height - 48f - 40f);
      var la = new Rect(view.x + 16f, view.center.y - 26f, 52f, 52f);
      var ra = new Rect(view.xMax - 68f, view.center.y - 26f, 52f, 52f);
      if (n > 1)
      {
        EditorGUIUtility.AddCursorRect(la, MouseCursor.Link);
        EditorGUIUtility.AddCursorRect(ra, MouseCursor.Link);
        if (GUI.Button(la, GUIContent.none, GUIStyle.none) && Neighbor(e, it, -1, true) is { } pv) Go(pv);
        if (GUI.Button(ra, GUIContent.none, GUIStyle.none) && Neighbor(e, it, 1, true) is { } nx) Go(nx);
      }
      UI.Rounded(view, C.Dark, 12f);
      UI.Outline(view, C.H(0x23252A), 1f, 12f);
      if (frames.Length > 0 && Event.current.type == EventType.Repaint)
      {
        int f = Mathf.Clamp((int)(t * fps), 0, frames.Length - 1);
        if (!_videoTex) _videoTex = new Texture2D(2, 2) { hideFlags = HideFlags.HideAndDontSave };
        if (f != _videoFrame) { _videoTex.LoadImage(File.ReadAllBytes(frames[f])); _videoFrame = f; }
        GUI.DrawTexture(new Rect(view.x + 1f, view.y + 1f, view.width - 2f, view.height - 2f), _videoTex, ScaleMode.ScaleToFit);
      }
      if (n > 1)
      {
        Circle(la, Glyph.Left, new Color(0f, 0f, 0f, 0.6f), Color.white);
        Circle(ra, Glyph.Right, new Color(0f, 0f, 0f, 0.6f), Color.white);
      }
      // seek bar: dragging pauses on that frame
      float seek = Slider(new Rect(view.x + 8f, view.yMax + 10f, view.width - 16f, 26f), t, 0f, length);
      if (Mathf.Abs(seek - t) > 0.0001f) { _videoPaused = true; SeekVideo(Mathf.Clamp(seek, 0f, Mathf.Max(0f, length - 0.001f))); }
    }

    /// <summary>Pictures/prefabs plus the first frame video: a variant with both shows a tab per file.</summary>
    private static int FileCount(Item it) => it.visuals.Count + (it.videos.Count > 0 ? 1 : 0);

    /// <summary>One chip per file (pictures first, then the video); returns the x after the last chip.</summary>
    private float FileTabs(Rect row, Item it)
    {
      float x = row.x;
      int count = FileCount(it);
      if (count < 2) return x;
      for (int i = 0; i < count; i++)
      {
        string label = Path.GetFileNameWithoutExtension(i < it.visuals.Count ? it.visuals[i] : it.videos[0]);
        var b = new Rect(x, row.y, TextW(label, 14, true) + 28f, 36f);
        bool on = i == Mathf.Min(_focusFile, count - 1);
        if (on || UI.IsHover(b)) UI.Rounded(b, on ? C.H(0x262A35) : C.Hover, 8f);
        GUI.Label(b, label, T(14, true, on ? Color.white : C.Sub, TextAnchor.MiddleCenter));
        EditorGUIUtility.AddCursorRect(b, MouseCursor.Link);
        if (GUI.Button(b, GUIContent.none, GUIStyle.none)) _focusFile = i;
        x = b.xMax + 6f;
      }
      return x + 10f;
    }

    private void DrawVisualStage(Rect r, Entry e, Item it, int n)
    {
      _focusFile = Mathf.Clamp(_focusFile, 0, it.visuals.Count - 1);
      var asset = it.visualAssets[_focusFile];
      // Tabs row: one chip per picture/prefab, actions on the right.
      var row = new Rect(r.x, r.y, r.width, 36f);
      FileTabs(row, it);
      float rx = row.xMax;
      Rect RightBtn(string label) { var b = new Rect(rx - TextW(label, 14) - 32f, row.y, TextW(label, 14) + 32f, 36f); rx = b.x - 8f; return b; }
      if (asset is Texture2D)
      {
        if (Btn(RightBtn("Open full size"), "Open full size")) EditorUtility.OpenWithDefaultApp(Path.GetFullPath(it.visuals[_focusFile]));
      }
      else if (asset is GameObject go)
      {
        if (_spawned.Count > 0 && Btn(RightBtn($"Clear spawns ({_spawned.Count})"), $"Clear spawns ({_spawned.Count})"))
        {
          foreach (var s in _spawned) if (s) Destroy(s);
          _spawned.Clear();
        }
        using (new EditorGUI.DisabledScope(!EditorApplication.isPlaying))
          if (Btn(RightBtn("Spawn in game"), "Spawn in game", on: EditorApplication.isPlaying, tip: "Play Mode only")) SpawnInGame(go);
        if (Btn(RightBtn("Restart"), "Restart")) { _t0 = EditorApplication.timeSinceStartup; _pausedAt = 0f; }
        string pl = _paused ? "Play" : "Pause";
        if (Btn(RightBtn(pl), pl))
        {
          if (!_paused) _pausedAt = AnimTime;
          else _t0 = EditorApplication.timeSinceStartup - _pausedAt;
          _paused = !_paused;
        }
      }

      var view = new Rect(r.x, row.yMax + 12f, r.width, r.height - 48f);
      // Arrow clicks first (the 3D viewport below would eat them), painted on top afterwards.
      var la = new Rect(view.x + 16f, view.center.y - 26f, 52f, 52f);
      var ra = new Rect(view.xMax - 68f, view.center.y - 26f, 52f, 52f);
      if (n > 1)
      {
        EditorGUIUtility.AddCursorRect(la, MouseCursor.Link);
        EditorGUIUtility.AddCursorRect(ra, MouseCursor.Link);
        if (GUI.Button(la, GUIContent.none, GUIStyle.none) && Neighbor(e, it, -1, true) is { } p) Go(p);
        if (GUI.Button(ra, GUIContent.none, GUIStyle.none) && Neighbor(e, it, 1, true) is { } q) Go(q);
      }
      UI.Rounded(view, C.Dark, 12f);
      UI.Outline(view, C.H(0x23252A), 1f, 12f);
      var inner = new Rect(view.x + 1f, view.y + 1f, view.width - 2f, view.height - 2f);
      switch (asset)
      {
        case Texture2D tex: DrawImageFit(inner, tex); break;
        case GameObject g:
          _focusAnimates = true;
          DrawPrefabView(inner, g);
          break;
      }
      if (n > 1)
      {
        Circle(la, Glyph.Left, new Color(0f, 0f, 0f, 0.6f), Color.white);
        Circle(ra, Glyph.Right, new Color(0f, 0f, 0f, 0.6f), Color.white);
      }
    }

    private void DrawSoundStage(Rect r, Entry e, Item it)
    {
      var c = it.Clip;
      UI.Rounded(r, C.Dark, 12f);
      UI.Outline(r, C.H(0x23252A), 1f, 12f);
      float pad = 48f, waveH = Mathf.Clamp(r.height - 300f, 120f, 320f);
      float blockH = 34f + 28f + 30f + waveH + 14f + 20f + 34f + 72f;
      float y = r.center.y - blockH * 0.5f, x = r.x + pad, w = r.width - pad * 2f;
      GUI.Label(new Rect(x, y, w, 34f), it.title, T(28, true));
      y += 34f;
      var (license, tags) = Meta(it);
      GUI.Label(new Rect(x, y, w, 24f), string.Join(" · ", new[] { it.artist, license, string.Join(", ", tags) }.Where(s => !string.IsNullOrEmpty(s))), T(16, false, C.Sub));
      y += 28f + 30f;
      var wr = new Rect(x, y, w, waveH);
      float p = Progress(c);
      Wave(wr, c, p, C.Accent);
      WaveSeek(wr, c, true);
      if (IsLoaded(c)) EditorGUI.DrawRect(new Rect(wr.x + wr.width * p - 1f, wr.y - 8f, 2f, wr.height + 16f), Color.white);
      y += waveH + 14f;
      for (int i = 0; i <= 4; i++)
      {
        float t = c.length * i / 4f, lx = wr.x + wr.width * i / 4f;
        var anchor = i == 0 ? TextAnchor.MiddleLeft : i == 4 ? TextAnchor.MiddleRight : TextAnchor.MiddleCenter;
        GUI.Label(new Rect(lx - (i == 0 ? 0f : i == 4 ? 80f : 40f), y, 80f, 20f), Clock(t), T(14, false, C.Faint, anchor));
      }
      y += 20f + 34f;
      Transport(new Vector2(r.center.x - 130f, y + 36f), e, it, 52f, 72f);
      float tx = r.center.x + 140f, ty = y + 18f;
      if (Btn(new Rect(tx, ty, 124f, 36f), "Auto-next", on: _autoNext, size: 14)) { _autoNext = !_autoNext; EditorPrefs.SetBool(Pref + "AutoNext", _autoNext); }
      if (Btn(new Rect(tx + 134f, ty, 86f, 36f), "Loop", on: _loopAudio, size: 14)) { _loopAudio = !_loopAudio; EditorPrefs.SetBool(Pref + "LoopAudio", _loopAudio); if (_audio) _audio.loop = _loopAudio; }
      SetVolume(Slider(new Rect(tx + 240f, ty + 8f, 140f, 20f), Volume, 0f, 1f));
      GUI.Label(new Rect(tx + 390f, ty, 40f, 36f), Mathf.RoundToInt(Volume * 100f).ToString(), T(14, false, C.Sub));
    }

    /// <summary>Filmstrip (pictures) or song strip around the current variant; click jumps there.</summary>
    private void DrawStrip(Rect r, Entry e, List<Item> items, int idx)
    {
      if (items.Count < 2) return;
      bool sound = items[Mathf.Max(0, idx)].SoundOnly;
      float tw = sound ? 300f : 200f, gap = 14f;
      int fit = Mathf.Max(1, Mathf.FloorToInt((r.width + gap) / (tw + gap)));
      int start = Mathf.Clamp(idx - fit / 2, 0, Mathf.Max(0, items.Count - fit));
      for (int k = 0; k < fit && start + k < items.Count; k++)
      {
        var it = items[start + k];
        var tr = new Rect(r.x + k * (tw + gap), r.y, tw, r.height);
        bool cur = start + k == idx;
        if (sound)
        {
          UI.Rounded(tr, C.Card, 9f);
          GUI.Label(new Rect(tr.x + 14f, tr.y + 10f, tw - 44f, 20f), $"{it.index + 1}. {it.title}", T(14, true));
          GUI.Label(new Rect(tr.x + 14f, tr.y + 32f, tw - 28f, 18f), it.artist ?? "", T(13, false, C.Dim));
          Wave(new Rect(tr.x + 14f, tr.yMax - 46f, tw - 28f, 32f), it.Clip, Progress(it.Clip), C.Accent);
        }
        else Thumb(tr, it, 9f);
        UI.Rounded(new Rect(tr.xMax - 22f, tr.y + 12f, 12f, 12f), RatingColor(Rating(e, it.v)), 4f);
        UI.Outline(tr, cur ? C.Accent : C.Line, cur ? 2f : 1f, 9f);
        EditorGUIUtility.AddCursorRect(tr, MouseCursor.Link);
        if (GUI.Button(tr, GUIContent.none, GUIStyle.none) && !cur)
        {
          bool playing = _audio && _audio.isPlaying;
          Go(it);
          if (playing && it.Clip != null) PlayItem(it);
        }
      }
    }

    private void DrawPanel(Rect r, Entry e, Item it, int idx, int n)
    {
      EditorGUI.DrawRect(r, C.Top);
      EditorGUI.DrawRect(new Rect(r.x, r.y, 1f, r.height), C.Line);
      var fb = Fb(e, it.v);
      GUILayout.BeginArea(new Rect(r.x + 26f, r.y + 24f, r.width - 52f, r.height - 48f));
      string label = it.SoundOnly ? $"SONG {idx + 1} / {n} · {Clock(Position(it.Clip))} / {Clock(it.Clip.length)}" : $"VARIANT {idx + 1} / {n}";
      GUILayout.Label(label, T(12, true, C.Dim));
      GUILayout.Space(10f);
      GUILayout.Label(it.title, T(24, true, C.Text, TextAnchor.UpperLeft, true));
      if (!string.IsNullOrEmpty(it.v.description))
      {
        GUILayout.Space(10f);
        GUILayout.Label(it.v.description, T(15, false, C.Sub, TextAnchor.UpperLeft, true));
      }
      if (!string.IsNullOrEmpty(e.data.question))
      {
        GUILayout.Space(16f);
        var q = GUILayoutUtility.GetRect(new GUIContent(e.data.question), Quest);
        UI.Rounded(q, C.Sel, 10f);
        UI.Outline(q, C.H(0x2B3A5A), 1f, 10f);
        GUI.Label(q, e.data.question, Quest);
      }
      foreach (var p in it.others)
      {
        GUILayout.Space(8f);
        if (Btn(GUILayoutUtility.GetRect(1f, 36f, GUILayout.ExpandWidth(true)), Path.GetFileName(p) + "  · open externally"))
          EditorUtility.OpenWithDefaultApp(Path.GetFullPath(p));
      }
      GUILayout.Space(22f);
      GUILayout.Label("RATING", T(12, true, C.Dim));
      GUILayout.Space(8f);
      RatingSeg(GUILayoutUtility.GetRect(1f, 54f, GUILayout.ExpandWidth(true)), e, it);
      GUILayout.Space(22f);
      GUILayout.Label("COMMENT", T(12, true, C.Dim));
      GUILayout.Space(8f);
      var ta = GUILayoutUtility.GetRect(1f, 180f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
      string next = TextBox(ta, fb.comment, "c_focus", "What works, what should change?");
      if (next != fb.comment) { fb.comment = next; SaveFeedback(e); }
      GUILayout.Space(16f);
      var hints = it.SoundOnly
          ? new[] { ("Space", "Play/Pause"), ("← →", "±10 s"), ("↑ ↓", "change song"), ("1 2 3", "rate + next song"), ("Enter", "write comment"), ("Esc", "back") }
          : new[] { ("← →", "change variant"), ("1 2 3", "rate"), ("Tab", "change image"), ("Enter", "write comment"), ("Esc", "back") };
      foreach (var (keys, text) in hints)
      {
        var hr = GUILayoutUtility.GetRect(1f, 24f, GUILayout.ExpandWidth(true));
        float x = hr.x;
        foreach (var k in keys.Split(' '))
        {
          float kw = TextW(k, 12, true) + 12f;
          Key(new Rect(x, hr.center.y - 10f, kw, 20f), k);
          x += kw + 4f;
        }
        GUI.Label(new Rect(hr.x + 110f, hr.y, hr.width - 110f, hr.height), text, T(13, false, C.Dim));
      }
      GUILayout.EndArea();
    }

    // ── Widgets ────────────────────────────────────────────────────────────────

    internal static float TextW(string s, int size, bool bold = false) => T(size, bold).CalcSize(new GUIContent(s)).x;
    private static Color Ink(Color fill) => fill.grayscale > 0.55f ? C.Bg : Color.white;

    internal static bool Btn(Rect r, string label, Color? fill = null, bool on = false, int size = 14, string tip = null, Color? text = null)
    {
      bool hover = UI.IsHover(r) && GUI.enabled;
      if (fill.HasValue) UI.Rounded(r, hover ? Color.Lerp(fill.Value, Color.white, 0.12f) : fill.Value, 9f);
      else
      {
        UI.Rounded(r, on ? C.Sel : hover ? C.Hover : C.Card2, 9f);
        UI.Outline(r, on ? C.Accent : C.Line2, 1f, 9f);
      }
      Color tc = text ?? (fill.HasValue ? Ink(fill.Value) : on ? C.AccentText : C.Text);
      if (!GUI.enabled) tc.a = 0.4f;
      GUI.Label(r, label, T(size, true, tc, TextAnchor.MiddleCenter));
      if (GUI.enabled) EditorGUIUtility.AddCursorRect(r, MouseCursor.Link);
      return GUI.Button(r, new GUIContent("", tip), GUIStyle.none);
    }

    private static bool IconBtn(Rect r, Texture icon, string tip)
    {
      UI.Rounded(r, UI.IsHover(r) ? C.Hover : C.Card2, 9f);
      UI.Outline(r, C.Line2, 1f, 9f);
      if (icon) GUI.DrawTexture(new Rect(r.center.x - 8f, r.center.y - 8f, 16f, 16f), icon);
      EditorGUIUtility.AddCursorRect(r, MouseCursor.Link);
      return GUI.Button(r, new GUIContent("", tip), GUIStyle.none);
    }

    private static bool Circle(Rect r, Glyph g, Color bg, Color fg, string tip = null)
    {
      UI.Rounded(r, UI.IsHover(r) ? Color.Lerp(bg, Color.white, 0.12f) : bg, r.width * 0.5f);
      DrawGlyph(r, g, fg, r.width * 0.36f);
      EditorGUIUtility.AddCursorRect(r, MouseCursor.Link);
      return GUI.Button(r, new GUIContent("", tip), GUIStyle.none);
    }

    private static bool CircleText(Rect r, string s)
    {
      UI.Rounded(r, UI.IsHover(r) ? C.Hover : C.Card2, r.width * 0.5f);
      GUI.Label(r, s, T(Mathf.RoundToInt(r.width * 0.3f), true, C.Sub, TextAnchor.MiddleCenter));
      EditorGUIUtility.AddCursorRect(r, MouseCursor.Link);
      return GUI.Button(r, GUIContent.none, GUIStyle.none);
    }

    private static void DrawGlyph(Rect r, Glyph g, Color col, float s)
    {
      if (Event.current.type != EventType.Repaint) return;
      Vector2 o = r.center;
      Handles.color = col;
      void Tri(Vector2 a, Vector2 b, Vector2 c) => Handles.DrawAAConvexPolygon(new Vector3[] { a, b, c });
      switch (g)
      {
        case Glyph.Play: o.x += s * 0.12f; Tri(o + new Vector2(-s * 0.45f, -s * 0.55f), o + new Vector2(s * 0.55f, 0f), o + new Vector2(-s * 0.45f, s * 0.55f)); break;
        case Glyph.Pause:
          EditorGUI.DrawRect(new Rect(o.x - s * 0.42f, o.y - s * 0.5f, s * 0.3f, s), col);
          EditorGUI.DrawRect(new Rect(o.x + s * 0.12f, o.y - s * 0.5f, s * 0.3f, s), col);
          break;
        case Glyph.Prev:
          EditorGUI.DrawRect(new Rect(o.x - s * 0.5f, o.y - s * 0.42f, s * 0.16f, s * 0.84f), col);
          Tri(o + new Vector2(s * 0.5f, -s * 0.42f), o + new Vector2(-s * 0.3f, 0f), o + new Vector2(s * 0.5f, s * 0.42f));
          break;
        case Glyph.Next:
          EditorGUI.DrawRect(new Rect(o.x + s * 0.34f, o.y - s * 0.42f, s * 0.16f, s * 0.84f), col);
          Tri(o + new Vector2(-s * 0.5f, -s * 0.42f), o + new Vector2(s * 0.3f, 0f), o + new Vector2(-s * 0.5f, s * 0.42f));
          break;
        case Glyph.Left: Tri(o + new Vector2(s * 0.3f, -s * 0.5f), o + new Vector2(-s * 0.4f, 0f), o + new Vector2(s * 0.3f, s * 0.5f)); break;
        case Glyph.Right: Tri(o + new Vector2(-s * 0.3f, -s * 0.5f), o + new Vector2(s * 0.4f, 0f), o + new Vector2(-s * 0.3f, s * 0.5f)); break;
      }
    }

    private static void Chevron(Vector2 c, bool open, Color color)
    {
      if (Event.current.type != EventType.Repaint) return;
      Handles.color = color;
      Handles.DrawAAConvexPolygon(open
          ? new Vector3[] { c + new Vector2(-4f, -2f), c + new Vector2(4f, -2f), c + new Vector2(0f, 3f) }
          : new Vector3[] { c + new Vector2(-2f, -4f), c + new Vector2(3f, 0f), c + new Vector2(-2f, 4f) });
    }

    internal static void Key(Rect r, string s, Color? ink = null)
    {
      UI.Rounded(r, ink.HasValue ? Color.clear : C.Side, 5f);
      UI.Outline(r, ink.HasValue ? new Color(ink.Value.r, ink.Value.g, ink.Value.b, 0.35f) : C.H(0x3A3D44), 1f, 5f);
      GUI.Label(r, s, T(12, true, ink ?? C.Dim, TextAnchor.MiddleCenter));
    }

    private static void Badge(Rect r, string s)
    {
      UI.Rounded(r, new Color(0f, 0f, 0f, 0.65f), 6f);
      GUI.Label(r, s, T(12, true, C.H(0xD0D3D8), TextAnchor.MiddleCenter));
    }

    internal static void Bar(Rect r, float t, Color fill)
    {
      UI.Rounded(r, C.Line2, r.height * 0.5f);
      if (t > 0f) UI.Rounded(new Rect(r.x, r.y, r.width * Mathf.Clamp01(t), r.height), fill, r.height * 0.5f);
    }

    private static void Chips(Rect r, string[] tags)
    {
      float x = r.x;
      foreach (var t in tags)
      {
        float w = TextW(t, 13) + 18f;
        if (x + w > r.xMax) break;
        var cr = new Rect(x, r.y, w, r.height);
        UI.Rounded(cr, C.Chip, r.height * 0.5f);
        GUI.Label(cr, t, T(13, false, C.Sub, TextAnchor.MiddleCenter));
        x += w + 6f;
      }
    }

    /// <summary>Gut / Anpassen / Nein with key hints; click again = clear.</summary>
    private void RatingSeg(Rect r, Entry e, Item it)
    {
      string cur = Rating(e, it.v);
      int size = r.height >= 50f ? 16 : 14;
      float gap = 6f, w = (r.width - gap * 2f) / 3f;
      for (int i = 0; i < Ratings.Length; i++)
      {
        var (label, color) = Ratings[i];
        var b = new Rect(r.x + i * (w + gap), r.y, w, r.height);
        bool on = cur == label;
        UI.Rounded(b, on ? color : UI.IsHover(b) ? C.Hover : C.Card2, 8f);
        if (!on) UI.Outline(b, C.Line2, 1f, 8f);
        Color ink = on ? Ink(color) : C.H(0xC8CCD2);
        string key = (i + 1).ToString();
        float lw = TextW(label, size, true), kw = 20f, total = w < 110f ? lw : lw + 8f + kw, x = b.center.x - total * 0.5f;
        GUI.Label(new Rect(x, b.y, lw, b.height), label, T(size, true, ink));
        if (w >= 110f) Key(new Rect(x + lw + 8f, b.center.y - 10f, kw, 20f), key, on ? ink : null);
        EditorGUIUtility.AddCursorRect(b, MouseCursor.Link);
        if (GUI.Button(b, GUIContent.none, GUIStyle.none)) { _sel = it.v.name; Rate(e, it, on ? "" : label, false); }
      }
    }

    /// <summary>One-line comment, edited in place (Enter / Esc leaves it).</summary>
    private void CommentField(Rect r, Entry e, Item it, string placeholder = "Comment …")
    {
      var fb = Fb(e, it.v);
      string name = "c_" + it.index;
      bool focused = GUI.GetNameOfFocusedControl() == name;
      UI.Rounded(r, C.Card, 8f);
      UI.Outline(r, focused ? C.Accent : C.Line, 1f, 8f);
      GUI.SetNextControlName(name);
      string next = EditorGUI.TextField(r, fb.comment ?? "", Field);
      if (next != fb.comment) { fb.comment = next; SaveFeedback(e); }
      if (string.IsNullOrEmpty(fb.comment) && !focused) GUI.Label(new Rect(r.x + 12f, r.y, r.width - 24f, r.height), placeholder, T(14, false, C.Faint));
    }

    internal static string TextBox(Rect r, string text, string name, string placeholder)
    {
      bool focused = GUI.GetNameOfFocusedControl() == name;
      UI.Rounded(r, C.Card, 10f);
      UI.Outline(r, focused ? C.Accent : C.Line, 1f, 10f);
      GUI.SetNextControlName(name);
      string next = EditorGUI.TextArea(r, text ?? "", Area);
      if (string.IsNullOrEmpty(text) && !focused) GUI.Label(new Rect(r.x + 14f, r.y + 12f, r.width - 28f, 22f), placeholder, T(15, false, C.Faint, TextAnchor.UpperLeft));
      return next;
    }

    /// <summary>Flat slider (track, fill, knob); drag anywhere on it.</summary>
    private static float Slider(Rect r, float v, float min, float max)
    {
      int id = GUIUtility.GetControlID(FocusType.Passive);
      var ev = Event.current;
      float t = Mathf.InverseLerp(min, max, v);
      var track = new Rect(r.x, r.center.y - 2.5f, r.width, 5f);
      UI.Rounded(track, C.Line2, 2.5f);
      UI.Rounded(new Rect(track.x, track.y, track.width * t, track.height), C.Text, 2.5f);
      UI.Rounded(new Rect(track.x + track.width * t - 7f, r.center.y - 7f, 14f, 14f), C.Text, 7f);
      EditorGUIUtility.AddCursorRect(r, MouseCursor.SlideArrow);
      float At() => Mathf.Lerp(min, max, Mathf.Clamp01((ev.mousePosition.x - r.x) / r.width));
      switch (ev.GetTypeForControl(id))
      {
        case EventType.MouseDown when ev.button == 0 && r.Contains(ev.mousePosition): GUIUtility.hotControl = id; v = At(); ev.Use(); break;
        case EventType.MouseDrag when GUIUtility.hotControl == id: v = At(); ev.Use(); break;
        case EventType.MouseUp when GUIUtility.hotControl == id: GUIUtility.hotControl = 0; ev.Use(); break;
      }
      return v;
    }

    /// <summary>Waveform (peaks baked once per clip), played part tinted.</summary>
    private void Wave(Rect r, AudioClip c, float progress, Color played)
    {
      if (Event.current.type != EventType.Repaint || c == null) return;
      var tex = WaveTex(c);
      var old = GUI.color;
      GUI.color = C.Wave;
      GUI.DrawTexture(r, tex, ScaleMode.StretchToFill, true);
      if (progress > 0f)
      {
        GUI.color = played;
        GUI.DrawTextureWithTexCoords(new Rect(r.x, r.y, r.width * progress, r.height), tex, new Rect(0f, 0f, progress, 1f));
      }
      GUI.color = old;
    }

    /// <summary>Click/drag on a waveform seeks; <paramref name="start"/> also starts playback. True on click.</summary>
    private bool WaveSeek(Rect r, AudioClip c, bool start)
    {
      int id = GUIUtility.GetControlID(FocusType.Passive);
      var ev = Event.current;
      EditorGUIUtility.AddCursorRect(r, MouseCursor.Link);
      void Scrub() => Seek(c, Mathf.Clamp01((ev.mousePosition.x - r.x) / r.width) * c.length);
      switch (ev.GetTypeForControl(id))
      {
        case EventType.MouseDown when ev.button == 0 && r.Contains(ev.mousePosition):
          GUIUtility.hotControl = id;
          Scrub();
          if (start && !IsPlaying(c)) TogglePlay(c);
          ev.Use();
          return true;
        case EventType.MouseDrag when GUIUtility.hotControl == id: Scrub(); ev.Use(); break;
        case EventType.MouseUp when GUIUtility.hotControl == id: GUIUtility.hotControl = 0; ev.Use(); break;
      }
      return false;
    }

    private static readonly MethodInfo MinMax = typeof(AudioImporter).Assembly.GetType("UnityEditor.AudioUtil")?.GetMethod("GetMinMaxData", BindingFlags.Static | BindingFlags.Public);

    /// <summary>Bars texture from the importer's min/max data (works for streamed clips, unlike GetData).</summary>
    private Texture2D WaveTex(AudioClip c)
    {
      if (_waves.TryGetValue(c, out var tex) && tex) return tex;
      const int bars = 300, bw = 3, h = 80;
      tex = new Texture2D(bars * bw, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
      var px = new Color32[bars * bw * h];
      var imp = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(c)) as AudioImporter;
      if (imp != null && MinMax?.Invoke(null, new object[] { imp }) is float[] d && d.Length > 0)
      {
        int stride = 2 * Mathf.Max(1, c.channels), points = d.Length / stride;
        var peaks = new float[bars];
        float max = 0.0001f;
        for (int b = 0; b < bars; b++)
        {
          int p0 = b * points / bars, p1 = Mathf.Max(p0 + 1, (b + 1) * points / bars);
          float m = 0f;
          for (int p = p0; p < p1 && p < points; p++)
            for (int k = 0; k < stride; k++) m = Mathf.Max(m, Mathf.Abs(d[p * stride + k]));
          peaks[b] = m;
          max = Mathf.Max(max, m);
        }
        var white = new Color32(255, 255, 255, 255);
        for (int b = 0; b < bars; b++)
        {
          int bh = Mathf.Clamp(Mathf.RoundToInt(peaks[b] / max * h), 2, h), y0 = (h - bh) / 2;
          for (int y = y0; y < y0 + bh; y++)
            for (int x = 0; x < bw - 1; x++) px[y * bars * bw + b * bw + x] = white;
        }
      }
      tex.SetPixels32(px);
      tex.Apply(false);
      return _waves[c] = tex;
    }

    // ── Images & prefabs ───────────────────────────────────────────────────────

    /// <summary>Fit into <paramref name="r"/>; upscaled pixel art stays crisp, renders and photos stay smooth (in-memory only).
    /// A "*_anim" PNG that is a horizontal strip of square frames plays at 8 fps (sprite animation previews).</summary>
    private void DrawImageFit(Rect r, Texture2D tex)
    {
      int frames = tex.name.EndsWith("_anim") && tex.width > tex.height && tex.width % tex.height == 0 ? tex.width / tex.height : 1;
      float scale = Mathf.Min(r.width * frames / tex.width, r.height / tex.height);
      tex.filterMode = scale >= 1.5f ? FilterMode.Point : FilterMode.Bilinear;
      if (frames == 1) { GUI.DrawTexture(r, tex, ScaleMode.ScaleToFit); return; }
      _sheetDrawn = true;
      int f = (int)(EditorApplication.timeSinceStartup * 8.0) % frames;
      float w = tex.height * scale;
      var dst = new Rect(r.center.x - w * 0.5f, r.center.y - w * 0.5f, w, w);
      GUI.DrawTextureWithTexCoords(dst, tex, new Rect((float)f / frames, 0f, 1f / frames, 1f));
    }

    private float Loop => Current?.data.loop > 0f ? Current.data.loop : _loop;
    private float AnimTime => _paused ? _pausedAt : (float)((EditorApplication.timeSinceStartup - _t0) % Loop);

    /// <summary>Static board thumbnail (game camera, mid-loop), rendered once per prefab.</summary>
    private Texture PrefabThumb(string path, GameObject prefab)
    {
      if (_thumbs.TryGetValue(path, out var tex) && tex != null) return tex;
      if (Event.current.type != EventType.Repaint) return null;
      _stage ??= new Stage(ReferencePath);
      return _thumbs[path] = _stage.RenderStatic(new Rect(0f, 0f, 480f, 270f), prefab, Loop * 0.5f, freeCam: false);
    }

    private void ClearThumbs()
    {
      foreach (var t in _thumbs.Values) if (t != null) DestroyImmediate(t);
      _thumbs.Clear();
    }

    private void DrawPrefabView(Rect r, GameObject prefab)
    {
      if (Event.current.type == EventType.Repaint)
      {
        _stage ??= new Stage(ReferencePath);
        GUI.DrawTexture(r, _stage.Render(r, prefab, AnimTime), ScaleMode.StretchToFill, false);
      }
      ViewportInput(r);
      string hint = _flying ? $"Flying · speed {_flySpeed:0.#}" : "RMB + WASD fly · LMB orbit · MMB pan · wheel zoom · double click = reset view";
      var hr = new Rect(r.x + 12f, r.yMax - 36f, TextW(hint, 13) + 20f, 24f);
      UI.Rounded(hr, new Color(0f, 0f, 0f, 0.55f), 6f);
      GUI.Label(hr, hint, T(13, false, C.H(0xD0D3D8), TextAnchor.MiddleCenter));
    }

    /// <summary>Scene-view controls: LMB orbit, RMB look + WASD/QE fly, MMB pan, wheel zoom (fly speed while RMB), double click reset.</summary>
    private void ViewportInput(Rect r)
    {
      int id = GUIUtility.GetControlID(FocusType.Passive);
      var e = Event.current;
      if (_stage == null) return;
      bool hot = GUIUtility.hotControl == id;
      if (hot || r.Contains(e.mousePosition))
        EditorGUIUtility.AddCursorRect(r, _flying ? MouseCursor.FPS : MouseCursor.Orbit);
      switch (e.type)
      {
        case EventType.MouseDown when r.Contains(e.mousePosition):
          if (e.button == 0 && e.clickCount == 2) _stage.ResetView();
          GUIUtility.hotControl = id;
          GUIUtility.keyboardControl = 0; // no text field eats WASD
          _flying = e.button == 1;
          _held.Clear();
          e.Use();
          break;
        case EventType.MouseDrag when hot:
          _shift = e.shift;
          if (e.button == 0) _stage.Orbit(e.delta.x * 0.4f, e.delta.y * 0.4f);
          else if (e.button == 1) _stage.Look(e.delta.x * 0.25f, e.delta.y * 0.25f);
          else _stage.Pan(e.delta.x, e.delta.y, r.height);
          e.Use();
          Repaint();
          break;
        case EventType.MouseUp when hot:
          GUIUtility.hotControl = 0;
          _flying = false;
          _held.Clear();
          e.Use();
          break;
        case EventType.ScrollWheel when hot || r.Contains(e.mousePosition):
          if (_flying) _flySpeed = Mathf.Clamp(_flySpeed * (e.delta.y < 0f ? 1.2f : 1f / 1.2f), 0.5f, 200f);
          else _stage.Zoom(e.delta.y);
          e.Use();
          Repaint();
          break;
        case EventType.KeyDown when _flying && hot:
          _shift = e.shift;
          if (e.keyCode != KeyCode.None) _held.Add(e.keyCode);
          e.Use();
          break;
        case EventType.KeyUp when _flying && hot:
          _shift = e.shift;
          _held.Remove(e.keyCode);
          e.Use();
          break;
      }
    }

    /// <summary>Local, unnetworked instance on the ground at the screen centre of the running game.</summary>
    private void SpawnInGame(GameObject prefab)
    {
      var cam = Camera.main;
      if (cam == null) return;
      var ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
      var pos = Physics.Raycast(ray, out var hit, 500f) ? hit.point : ray.GetPoint(30f);
      _spawned.RemoveAll(g => !g);
      _spawned.Add(Instantiate(prefab, pos + prefab.transform.position, prefab.transform.rotation));
    }

    // ── Audio (hidden AudioSource: plays in edit mode, can seek, pause and change volume) ─────

    private AudioSource _audio;
    private bool _audioPaused, _loopAudio, _autoNext = true;

    private AudioSource Audio
    {
      get
      {
        if (_audio) return _audio;
        _audio = EditorUtility.CreateGameObjectWithHideFlags("MockupViewerAudio", HideFlags.HideAndDontSave, typeof(AudioSource)).GetComponent<AudioSource>();
        _audio.playOnAwake = false;
        _audio.spatialBlend = 0f;
        _audio.ignoreListenerPause = true; // stays audible while the game's pause menu pauses the AudioListener
        _audio.loop = _loopAudio;
        _audio.volume = Volume;
        return _audio;
      }
    }

    private static float Volume => EditorPrefs.GetFloat(VolumePref, 0.8f);

    private void SetVolume(float v)
    {
      if (Mathf.Approximately(v, Volume)) return;
      EditorPrefs.SetFloat(VolumePref, v);
      if (_audio) _audio.volume = v;
    }

    /// <summary>Clip is the player's current one and playing or paused (not stopped / ended).</summary>
    private bool IsLoaded(AudioClip c) => c != null && _audio && _audio.clip == c && (_audio.isPlaying || _audioPaused);
    private bool IsPlaying(AudioClip c) => c != null && _audio && _audio.clip == c && _audio.isPlaying;
    private float Position(AudioClip c) => IsLoaded(c) ? _audio.time : 0f;
    private float Progress(AudioClip c) => IsLoaded(c) && c.length > 0f ? _audio.time / c.length : 0f;
    private static string Clock(float s) => $"{(int)s / 60}:{(int)s % 60:00}";

    /// <summary>Play / pause / resume; another clip starts from the top.</summary>
    private void TogglePlay(AudioClip c)
    {
      var a = Audio;
      if (a.clip != c) { a.Stop(); a.clip = c; _audioPaused = false; }
      if (a.isPlaying) { a.Pause(); _audioPaused = true; }
      else if (_audioPaused) { a.UnPause(); _audioPaused = false; }
      else a.Play();
    }

    private void PlayItem(Item it)
    {
      if (it?.Clip == null) return;
      StopClips();
      TogglePlay(it.Clip);
    }

    /// <summary>Jump to <paramref name="t"/> seconds; a clip that is not loaded yet is cued there, paused.</summary>
    private void Seek(AudioClip c, float t)
    {
      if (c == null) return;
      var a = Audio;
      if (!IsLoaded(c)) { a.Stop(); a.clip = c; a.Play(); a.Pause(); _audioPaused = true; }
      a.time = Mathf.Clamp(t, 0f, Mathf.Max(0f, c.length - 0.05f));
    }

    private void StopClips()
    {
      if (_audio) _audio.Stop();
      _audioPaused = false;
      _wasPlaying = false; // a deliberate stop is no "song ended"
    }

    /// <summary>Auto-next: the song ran out, play the next one in the filtered order (selection follows when it was on the old one).</summary>
    private void OnClipEnded()
    {
      var e = Current;
      if (e == null || !_autoNext || _loopAudio || !_audio) return;
      var ended = Items(e).FirstOrDefault(i => i.Clip == _audio.clip);
      if (ended == null || ended.videos.Count > 0) return;   // a video's sound loops with the video, no auto-next
      var next = Neighbor(e, ended, 1);
      if (next?.Clip == null) return;
      if (_sel == ended.v.name || _focus == ended.v.name) Go(next);
      PlayItem(next);
      Repaint();
    }

    // ── Claude: render a prefab mockup to a PNG (to check it before showing it) ─────

    /// <summary>Same image the window shows. Call from an editor eval (unity-mcp).</summary>
    public static string RenderPng(string prefabPath, float time, string outPng, string reference = DefaultReference, int w = 1280, int h = 720)
    {
      var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
      if (prefab == null) return "Prefab missing: " + prefabPath;
      var stage = new Stage(reference);
      try
      {
        File.WriteAllBytes(outPng, stage.RenderStatic(new Rect(0, 0, w, h), prefab, time).EncodeToPNG());
        return outPng;
      }
      finally { stage.Dispose(); }
    }

    // ── Preview stage: one instance per prefab, camera framed on its bounds ─────

    private sealed class Stage : IDisposable
    {
      private const float Pitch = 20f, Yaw = 150f, Fov = 35f; // three-quarter front view of avatars (they face +z)
      private readonly PreviewRenderUtility _pru = new();
      private readonly Dictionary<GameObject, GameObject> _instances = new();
      private float _distance = 10f;
      // Free camera: off = framed default view; taken over on the first user input, world-fixed afterwards.
      private bool _free;
      private Vector3 _camPos;
      private float _camYaw, _camPitch, _pivotDist;
      private GameObject _reference;
      private string _referencePath;

      private Quaternion CamRot => Quaternion.Euler(_camPitch, _camYaw, 0f);
      private Vector3 Pivot => _camPos + CamRot * Vector3.forward * _pivotDist;

      private void TakeOver()
      {
        if (_free) return;
        var tf = _pru.camera.transform;
        _camPos = tf.position;
        _camYaw = tf.eulerAngles.y;
        _camPitch = Mathf.DeltaAngle(0f, tf.eulerAngles.x);
        _pivotDist = _distance;
        _free = true;
      }

      public void Orbit(float yaw, float pitch)
      {
        TakeOver();
        var pivot = Pivot;
        _camYaw += yaw;
        _camPitch = Mathf.Clamp(_camPitch + pitch, -89f, 89f);
        _camPos = pivot - CamRot * Vector3.forward * _pivotDist;
      }

      public void Look(float yaw, float pitch)
      {
        TakeOver();
        _camYaw += yaw;
        _camPitch = Mathf.Clamp(_camPitch + pitch, -89f, 89f);
      }

      public void Fly(Vector3 local) { TakeOver(); _camPos += CamRot * local; }

      public void Pan(float dx, float dy, float viewHeight)
      {
        TakeOver();
        // World units per pixel at the pivot distance, so the pivot sticks to the mouse.
        float k = 2f * _pivotDist * Mathf.Tan(Fov * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1f, viewHeight);
        _camPos += CamRot * new Vector3(-dx * k, dy * k, 0f);
      }

      public void Zoom(float d)
      {
        TakeOver();
        float step = _pivotDist * d * 0.05f;
        _camPos -= CamRot * Vector3.forward * step;
        _pivotDist = Mathf.Max(0.05f, _pivotDist + step);
      }

      public void ResetView() => _free = false;

      public Stage(string reference = "")
      {
        SetReference(reference);
        var cam = _pru.camera;
        cam.nearClipPlane = 0.05f;
        cam.farClipPlane = 2000f;
        cam.fieldOfView = Fov;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = UI.Hex(0x86B9D6);
        cam.GetUniversalAdditionalCameraData().renderPostProcessing = true;
        _pru.ambientColor = new Color(0.45f, 0.45f, 0.5f);
      }

      private void Prepare(GameObject prefab, float t, bool freeCam = true)
      {
        if (!_instances.TryGetValue(prefab, out var inst) || inst == null)
        {
          _instances[prefab] = inst = _pru.InstantiatePrefabInScene(prefab);
          inst.transform.position = Vector3.zero;
          // Fixed seed: Simulate(restart) every frame would otherwise re-roll every particle each repaint (flicker).
          foreach (var ps in inst.GetComponentsInChildren<ParticleSystem>(true))
          {
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ps.useAutoRandomSeed = false;
          }
        }
        foreach (var kv in _instances) if (kv.Value != null) kv.Value.SetActive(kv.Key == prefab);

        // shortcut: restart + simulate to t every frame, cost grows with the loop length; fine for short VFX loops.
        foreach (var ps in inst.GetComponentsInChildren<ParticleSystem>(true))
          if (ps.transform.parent == null || ps.transform.parent.GetComponentInParent<ParticleSystem>(true) == null)
            ps.Simulate(t, true, true, true);
        foreach (var a in inst.GetComponentsInChildren<Animator>(true))
        {
          a.cullingMode = AnimatorCullingMode.AlwaysAnimate; // culled animators (e.g. the NPC) never update in a preview scene
          a.Rebind();
          a.Update(t);
        }

        var cam = _pru.camera;
        var rot = Quaternion.Euler(Pitch, Yaw, 0f);
        var b = Bounds(inst);
        if (_reference)
        {
          // Size reference: the avatar stands to the right of the mockup (as seen from the default view).
          var right = Vector3.ProjectOnPlane(rot * Vector3.right, Vector3.up).normalized;
          _reference.transform.SetPositionAndRotation(new Vector3(b.center.x, 0f, b.center.z) + right * (Mathf.Max(b.extents.x, b.extents.z) + 0.5f), Quaternion.Euler(0f, 180f + Yaw, 0f));
          foreach (var a in _reference.GetComponentsInChildren<Animator>(true))
          {
            a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            a.Rebind();
            a.Update(t);
          }
          b.Encapsulate(Bounds(_reference));
        }
        if (_free && freeCam) cam.transform.SetPositionAndRotation(_camPos, CamRot);
        else
        {
          // Frame the renderer bounds so a cow and a mothership both fill the view.
          _distance = Mathf.Max(0.5f, b.extents.magnitude / Mathf.Sin(Fov * 0.5f * Mathf.Deg2Rad) * 1.05f);
          cam.transform.SetPositionAndRotation(b.center - rot * Vector3.forward * _distance, rot);
        }

        // Script-driven mockups (no Play mode in the preview): any component with
        // public void MockupSample(float t, Camera cam) poses itself for time t.
        foreach (var mb in inst.GetComponentsInChildren<MonoBehaviour>(true))
          mb?.GetType().GetMethod("MockupSample", new[] { typeof(float), typeof(Camera) })?.Invoke(mb, new object[] { t, cam });
      }

      private static Bounds Bounds(GameObject go)
      {
        var renderers = go.GetComponentsInChildren<Renderer>();
        var b = renderers.Length > 0 ? renderers[0].bounds : new Bounds(go.transform.position, Vector3.one);
        foreach (var r in renderers) b.Encapsulate(r.bounds);
        return b;
      }

      public Texture Render(Rect r, GameObject prefab, float t)
      {
        Prepare(prefab, t);
        _pru.BeginPreview(r, GUIStyle.none);
        _pru.Render(true);
        return _pru.EndPreview();
      }

      public Texture2D RenderStatic(Rect r, GameObject prefab, float t, bool freeCam = true)
      {
        Prepare(prefab, t, freeCam);
        _pru.BeginStaticPreview(r);
        _pru.Render(true);
        return _pru.EndStaticPreview();
      }

      public void SetReference(string path)
      {
        if (path == _referencePath) return;
        _referencePath = path;
        if (_reference) Object.DestroyImmediate(_reference);
        var prefab = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(path);
        _reference = prefab ? _pru.InstantiatePrefabInScene(prefab) : null;
      }

      public void Dispose() => _pru.Cleanup();
    }
  }

  /// <summary>Mockup images import uncompressed and full size, so what is shown is what was rendered.</summary>
  internal class MockupTextureImport : AssetPostprocessor
  {
    private void OnPreprocessTexture()
    {
      if (!assetPath.StartsWith(MockupViewerWindow.Root + "/")) return;
      var ti = (TextureImporter)assetImporter;
      ti.textureType = TextureImporterType.Default;
      ti.textureCompression = TextureImporterCompression.Uncompressed;
      ti.mipmapEnabled = false;
      ti.npotScale = TextureImporterNPOTScale.None;
      ti.maxTextureSize = 8192;
      ti.isReadable = false;
    }

    /// <summary>Mockup audio streams (music libraries hold 100+ full songs; Decompress On Load would eat GBs).</summary>
    private void OnPreprocessAudio()
    {
      if (!assetPath.StartsWith(MockupViewerWindow.Root + "/")) return;
      var ai = (AudioImporter)assetImporter;
      var s = ai.defaultSampleSettings;
      s.loadType = AudioClipLoadType.Streaming;
      ai.defaultSampleSettings = s;
    }
  }
}
