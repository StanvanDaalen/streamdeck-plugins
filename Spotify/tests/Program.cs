using System.Net.Http.Headers;
using StanSpotify;
var now = DateTimeOffset.UtcNow;
void Check(bool ok, string name) { if (!ok) throw new Exception(name); Console.WriteLine("PASS " + name); }
var c = new ApiCooldown();
c.Observe(null, true, now);
Check(c.Until == now.AddHours(1), "quota without Retry-After pauses for one hour");
Check(c.Active(now.AddMinutes(59)) && !c.Active(now.AddHours(1)), "requests resume only at deadline");
c.Observe(null, true, c.Until);
Check(c.Delay == TimeSpan.FromHours(2), "repeated quota errors back off");
c.Observe(new RetryConditionHeaderValue(TimeSpan.FromSeconds(123)), true, now);
Check(c.Until == now.AddSeconds(123), "Retry-After seconds honored");
c.Observe(new RetryConditionHeaderValue(now.AddHours(30)), true, now);
Check(c.Until == now.AddHours(30), "Retry-After date honored beyond fallback cap");
c.Reset();
c.Observe(null, false, now);
Check(c.Until == now.AddMinutes(1), "ordinary rate limit fallback");
c.Observe(new RetryConditionHeaderValue(now.AddMinutes(-1)), true, now);
Check(c.Until == now.AddHours(1), "expired header does not cause immediate retry");
for (int i=0;i<10;i++) c.Observe(null,true,c.Until);
Check(c.Delay == TimeSpan.FromHours(24), "fallback capped at 24 hours");
c.Reset();
Check(!c.Active(now) && c.Delay == TimeSpan.Zero, "successful request resets backoff");

// ---------- keys that belong together ----------
Blocks.Cell[] Grid(int column, int row, int w, int h) => Enumerable.Range(0, w * h).Select(i => new Blocks.Cell($"{column + i % w},{row + i / w}", column + i % w, row + i / w)).ToArray();
foreach (var size in new[] { 2, 3, 4 })
    for (int x = 0; x + size <= 9; x++)
        for (int y = 0; y + size <= 4; y++)
        {
            var places = Blocks.Squares(Grid(x, y, size, size).Reverse(), size);
            if (places.Any(p => p.Key != $"{x + p.Value.Column},{y + p.Value.Row}" || p.Value.Block != 0)) throw new Exception($"cover {size} at {x},{y}");
        }
Console.WriteLine("PASS a cover of 2x2, 3x3 and 4x4 has the right pieces anywhere on the page");
var two = Blocks.Squares(Grid(0, 0, 4, 2), 2);
Check(two["1,1"] == (1, 1, 0) && two["2,1"] == (0, 1, 1), "two covers side by side are two blocks");
var part = Blocks.Squares(Grid(1, 0, 3, 3).Where(c => c.Id != "1,0"), 3);
Check(part["2,0"] == (1, 0, 0) && part["1,1"] == (0, 1, 0), "a missing corner does not move the others");
var rows = Blocks.Rows(Grid(0, 1, 3, 1).Concat(Grid(4, 1, 2, 1)));
Check(rows["2,1"] == (2, 3) && rows["4,1"] == (0, 2), "a gap makes two titles");
Check(Blocks.Touching(Grid(0, 0, 2, 2).Concat(Grid(4, 0, 2, 2)).ToList(), "0,0").Count == 4, "settings only go to the keys that touch");
