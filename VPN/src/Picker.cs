using System.Text.Json.Nodes;
using StanDialCover;

namespace VpnControl;

/// <summary>
/// The countries over all dials of a Stream Deck: one on each dial, and on the last one a list with the rest to turn
/// through. Opened by a key or by a tap on the VPN dial. Everything here runs inside the gate.
/// </summary>
internal sealed partial class Plugin
{
    /// <summary>The usual ones in the order for the dials: the first five on six dials, the rest in the list.</summary>
    private static readonly string[] OnDials = { "NL", "GB", "DE", "BE", "FR", "US", "ES", "IT", "CH", "SE", "CA", "JP" };

    private sealed class Picker(Cover cover, string device, List<string> codes)
    {
        public readonly Cover Cover = cover;
        public readonly string Device = device;
        /// <summary>The dials in use, from left to right.</summary>
        public readonly List<string> Dials = cover.Dials.Take(codes.Count).Select(d => d.Context).ToList();
        public readonly Dictionary<string, string> Drawn = new();
        public int At;
        /// <summary>One country per dial when they all fit; otherwise the last dial has the list.</summary>
        public int Fixed => codes.Count > Dials.Count ? Dials.Count - 1 : codes.Count;
        public List<string> Rest => codes.Skip(Fixed).ToList();
        public string Code(int dial) => dial < Fixed ? codes[dial] : Rest[At];
    }

    private Picker? _picker;
    private CoverHost? _host;

    private static bool Picks(Ctx c) => !c.Dial && c.Settings["pick"] is JsonValue v && v.TryGetValue<bool>(out var on) && on;

    /// <summary>False when there are too few dials to be of use.</summary>
    private async Task<bool> OpenPicker(string device, Ctx? by)
    {
        ClosePicker();
        var cover = await Cover.Open(device, Store.Log, TimeSpan.FromSeconds(8));
        // On the VPN dial alone it would only show what the dial already does.
        if (cover.Dials.Count < (by?.Dial == true ? 2 : 1)) { cover.Dispose(); return false; }
        var codes = by != null ? ListFor(by, OnDials).Select(x => x.Code).ToList() : OnDials.ToList();
        var p = _picker = new Picker(cover, device, codes);
        if (Chrome.State is { On: true } s && p.Rest.IndexOf(s.Country) is > 0 and var at) p.At = at; // the list starts at the one that is on
        cover.Event += (id, m) => WithGate(() => PickerEvent(p, id, m));
        cover.Start(cover.Dials.Take(p.Dials.Count));
        await RenderAll();
        return true;
    }

    private void ClosePicker()
    {
        _picker?.Cover.Dispose();
        _picker = null;
    }

    private async Task PickerEvent(Picker p, string id, JsonObject m)
    {
        if (_picker != p) return;
        if ((string?)m["event"] == "idle") { await PickerIdle(p); return; }
        if (p.Dials.IndexOf(id) is not (>= 0 and var dial)) return;
        switch ((string?)m["event"])
        {
            case "gone": ClosePicker(); await RenderAll(); break; // another page, or another plugin has the dials
            case "dialRotate" when dial >= p.Fixed:
                p.At = (p.At + ((int?)m["ticks"] ?? 0) % p.Rest.Count + p.Rest.Count) % p.Rest.Count;
                RenderPicker();
                break;
            case "dialDown" or "touchTap":
                var code = p.Code(dial);
                await Go(code, Chrome.State is { On: true } s && s.Country == code);
                break;
        }
    }

    /// <summary>After a choice: long enough to see that it is on.</summary>
    private void PickerChosen()
    {
        if (_picker is not { } p) return;
        _ = Task.Delay(1300).ContinueWith(_ => WithGate(async () => { if (_picker == p && _busy == null) { ClosePicker(); await RenderAll(); } }));
    }

    /// <summary>Without a key for the countries in view nothing says how to go back: then it goes by itself.</summary>
    private async Task PickerIdle(Picker p)
    {
        if (_busy != null || _all.Values.Any(c => c.Device == p.Device && Picks(c))) return;
        ClosePicker();
        await RenderAll();
    }

    private void RenderPicker()
    {
        if (_picker is not { } p) return;
        for (int i = 0; i < p.Dials.Count; i++)
        {
            var country = Nord.Find(p.Code(i));
            var (look, text) = StateOf(country.Code);
            // Only what is about this country: "Chrome closed" on every dial would hide which country is where.
            if (look != Look.Error && Login.Ready) text = look == Look.Busy && _busy != "off" ? "Connecting…" : "";
            var name = text.Length > 0 ? text : country.Name;
            var rest = i < p.Fixed ? null : p.Rest;
            var around = rest == null ? [country] : new[] { -1, 0, 1 }.Select(d => Nord.Find(rest[(p.At + d + rest.Count) % rest.Count])).ToArray();
            // Drawn only when something changed: this comes by every second.
            var now = string.Join('|', look, name, p.At, string.Join(',', around.Select(x => x.Code + x.Name + (Nord.Flag(x.Code) != null))));
            if (p.Drawn.GetValueOrDefault(p.Dials[i]) == now) continue;
            p.Drawn[p.Dials[i]] = now;
            p.Cover.Show(p.Dials[i], rest == null ? Art.CountryDial(country, look, name) : Art.ListDial(around, look, name, p.At, rest.Count));
        }
    }

    /// <summary>The key for the countries: four of them, or the one that is on when no other key shows it.</summary>
    private string PickKey(Ctx c)
    {
        bool open = _picker?.Device == c.Device;
        var style = StyleOf(c);
        if (Chrome.State is { On: true, Country.Length: 2 } s && !_all.Values.Any(o => o != c && !o.Dial && !Picks(o) && o.Device == c.Device && CountryOf(o) == s.Country))
            return style.Chosen ? Art.StyledKey(Nord.Find(s.Country), StateOf(s.Country).Look, "", style, open) : Art.FlagKey(Nord.Find(s.Country), StateOf(s.Country).Look, open);
        var four = ListFor(c, OnDials).Select(x => x.Code).Take(4).ToArray();
        var look = _busy is { Length: 2 } ? Look.Busy : Look.Off;
        if (!style.Chosen) return Art.FourKey(four, look, open);
        return Art.StyledFour(four, look == Look.Off && _error != null && DateTime.UtcNow < _errorUntil ? Look.Error : look, style, open);
    }
}
