using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

static class Program
{
    static int _failed, _passed;

    static void Check(string name, bool ok)
    {
        if (ok) { _passed++; return; }
        _failed++;
        Console.WriteLine("FAIL " + name);
    }

    // Refused = handed on as a network failure with nothing of the answer in it.
    static bool Refused(Core.Reply reply, string error) => reply.Code == 0 && reply.Data == null && !reply.Ok && reply.Error == error;

    static Core.Command Cmd(string json) => Core.ParseCommand(Core.ParseJson(json));

    static int Main()
    {
        // Signature: the pinned vector of the protocol.
        var token = "flute_srv_000000000000000000000000000000000000000000000000";
        Check("cfg text", Core.CfgText("cheat\nownerid 7656 \"x\";quit\0", 128) == "cheat ownerid 7656 x quit"
            && Core.CfgText(new string('a', 200), 128).Length == 128 && Core.CfgText(null, 64, "unnamed") == "unnamed"
            && Core.CfgText(" \r\n ", 64, "unnamed") == "unnamed" && Core.CfgText("Привет", 64) == "Привет");
        Check("sign vector", Core.Sign(token, 1790000000000, "post", "/api/v1/link/sync", Encoding.UTF8.GetBytes("{}"), "0123456789abcdef0123456789abcdef")
            == "sha256=509dbb33cb45c3632c295cbc3d9aed2784d5184729aa4210a11be4aa8aa88a29");
        Check("always blocked", Core.FindBlocked("o.load EvilPlugin", Core.AlwaysBlocked) == "o.load"
            && Core.FindBlocked("say hi; C.GRANT user 1 *", Core.AlwaysBlocked) == "c.grant"
            && Core.FindBlocked("oxide.usergroup add 7656 admin", Core.AlwaysBlocked) == "oxide.usergroup"
            && Core.FindBlocked("exec server.cfg", Core.AlwaysBlocked) == "exec"
            && Core.FindBlocked("say o.load", Core.AlwaysBlocked) == null && Core.FindBlocked("inventory.giveto 7656 wood 1", Core.AlwaysBlocked) == null);
        Check("privileged groups", Core.PrivilegedGroup("Admin", new[] { "admin" }, null) == "protected group"
            && Core.PrivilegedGroup("mods", new[] { "admin" }, new[] { "kits.use", "oxide.grant" }) == "it holds oxide.grant"
            && Core.PrivilegedGroup("helpers", new[] { "admin" }, new[] { "adminradar.admin" }) != null
            && Core.PrivilegedGroup("vip", new[] { "admin" }, new[] { "kits.vip", "skins.use" }) == null
            && Core.PrivilegedGroup("vip", new string[0], new string[0]) == null);
        Check("grantable groups", Core.Grantable(new[] { "default", "admin", "vip", "mods" }, new[] { "admin" },
                g => g == "mods" ? new[] { "oxide.grant" } : new string[0]).SequenceEqual(new[] { "default", "vip" }));
        Check("key id vector", Core.KeyId(token) == "198d655d2b718c74ee009a316dccfb17");
        Check("https only unless allowed", Core.CheckUrl("https://site.example", false) == null
            && Core.CheckUrl("http://site.example", false) != null && Core.CheckUrl("http://127.0.0.1:8088", true) == null
            && Core.CheckUrl("ftp://site.example", true) != null && Core.CheckUrl("site.example", true) != null && Core.CheckUrl(null, true) != null);
        Check("timestamp grows", Core.NextTimestamp(100, 200) == 200 && Core.NextTimestamp(200, 200) == 201 && Core.NextTimestamp(200, 50) == 201);
        Check("target keeps prefix and query", Core.RequestTarget("https://x.test/cms/api/v1/link/menu?identity=steam%3A76561198000000001&locale=ru")
            == "/cms/api/v1/link/menu?identity=steam%3A76561198000000001&locale=ru");

        // Signed answers: the pinned vector, then every way an answer can be wrong.
        var nonce = "0123456789abcdef0123456789abcdef";
        var signedBody = "{\"ok\":true,\"data\":{}}";
        var good = "sha256=62e84f9e7f19ab2ae80abdd78c0f2841f5f5571eedec5f5091028e4b16a20edd";
        Check("answer vector", Core.AnswerSignature(token, nonce, 200, signedBody) == good);
        Func<string, string, string> wrap = (body, sig) => new JObject { ["signed"] = body, ["signature"] = sig }.ToString(Formatting.None);
        var opened = Core.OpenAnswer(token, nonce, 200, wrap(signedBody, good));
        Check("signed answer is read", opened.Ok && opened.Code == 200 && opened.Error == null);
        var withCommands = "{\"data\":{\"commands\":[{\"id\":1,\"kind\":\"raw\",\"command\":\"quit\"}]},\"errors\":[]}";
        Check("changed body is refused", Refused(Core.OpenAnswer(token, nonce, 200, wrap(withCommands, good)), "bad_answer_signature"));
        Check("another nonce is refused", Refused(Core.OpenAnswer(token, "ffffffffffffffffffffffffffffffff", 200, wrap(signedBody, good)), "bad_answer_signature"));
        Check("another status is refused", Refused(Core.OpenAnswer(token, nonce, 201, wrap(signedBody, good)), "bad_answer_signature"));
        Check("another token is refused", Refused(Core.OpenAnswer(token + "x", nonce, 200, wrap(signedBody, good)), "bad_answer_signature"));
        Check("short or empty signature is refused", Refused(Core.OpenAnswer(token, nonce, 200, wrap(signedBody, "sha256=")), "bad_answer_signature")
            && Refused(Core.OpenAnswer(token, nonce, 200, wrap(signedBody, good.Substring(0, 70))), "bad_answer_signature"));
        Check("unsigned answer of an old site is refused", Refused(Core.OpenAnswer(token, nonce, 200, withCommands), "unsigned_answer"));
        Check("signature that is not a string is refused", Refused(Core.OpenAnswer(token, nonce, 200, "{\"signed\":{\"data\":{}},\"signature\":1}"), "unsigned_answer"));
        Check("proxy error page is a plain failure", Refused(Core.OpenAnswer(token, nonce, 502, "<html>Bad gateway</html>"), "http_502")
            && Refused(Core.OpenAnswer(token, nonce, 200, ""), "unsigned_answer") && Refused(Core.OpenAnswer(token, nonce, 0, null), null));
        var rejected = Core.OpenAnswer(token, nonce, 401, "{\"data\":{\"commands\":[{\"id\":1}]},\"errors\":[{\"code\":\"whatever\"}]}");
        Check("plain 401 says only 'token rejected'", rejected.Code == 401 && rejected.Error == "unauthorized" && rejected.Data == null && !rejected.Ok);
        var signedError = "{\"data\":null,\"errors\":[{\"code\":\"too_many_requests\",\"message\":\"slow down\"}]}";
        var limited = Core.OpenAnswer(token, nonce, 429, wrap(signedError, Core.AnswerSignature(token, nonce, 429, signedError)));
        Check("signed error is read", limited.Code == 429 && limited.Error == "too_many_requests" && !limited.Ok);
        var cyr = "{\"data\":{\"message\":\"Привет\"}}";
        var outer = "{\"signed\":\"{\\\"data\\\":{\\\"message\\\":\\\"\\u041f\\u0440\\u0438\\u0432\\u0435\\u0442\\\"}}\",\"signature\":\"" + Core.AnswerSignature(token, nonce, 200, cyr) + "\"}";
        Check("signature covers the unescaped text", (string)Core.OpenAnswer(token, nonce, 200, outer).Data["message"] == "Привет");
        Check("fixed-time compare", Core.FixedEquals("abc", "abc") && !Core.FixedEquals("abc", "abd") && !Core.FixedEquals("abc", "ab") && !Core.FixedEquals(null, "a"));
        var n1 = Core.NewNonce();
        Check("nonce", n1.Length == 32 && n1.All(c => "0123456789abcdef".IndexOf(c) >= 0) && n1 != Core.NewNonce());

        // Menu tree.
        var root = Core.ParseJson(@"{""id"":""root"",""type"":""page"",""label"":""Menu"",""items"":[
            {""id"":""shop"",""type"":""page"",""label"":""Shop"",""items"":[
                {""id"":""shop.vip"",""type"":""button"",""label"":""VIP 30 days"",""label_short"":""VIP"",""price_label"":""99 FC"",""disabled"":false,""action"":{""type"":""charge_and_deliver""}},
                {""id"":""shop.old"",""type"":""button"",""label"":""Old"",""disabled"":true,""reason"":""Not enough funds""},
                {""id"":""shop.note"",""type"":""info"",""label"":""Prices in FC""},
                {""id"":""shop.new"",""type"":""slider"",""label"":""From a newer site""}]},
            {""id"":""core.settings"",""type"":""page"",""label"":""Settings"",""items"":[{""id"":""s.dm"",""type"":""toggle"",""label"":""Messages"",""value"":true}]}]}");
        var path = new List<string> { "shop" };
        var shop = Core.MenuRowsOf(Core.MenuPage(root, path));
        Check("menu rows", shop.Count == 3 && shop[0].Price == "99 FC" && shop[0].Selectable && shop[1].Disabled && !shop[1].Selectable && shop[1].Reason == "Not enough funds"
            && shop[2].Type == "info" && !shop[2].Selectable);
        Check("toggle value", Core.MenuRowsOf(Core.MenuPage(root, new List<string> { "core.settings" })).Single().Value);
        var gone = new List<string> { "shop", "shop.vip", "deeper" };
        Check("a path through a missing page stops at the last real one", (string)Core.MenuPage(root, gone)["id"] == "shop" && gone.Count == 1);
        var stale = new List<string> { "removed" };
        Check("a removed page falls back to the root", (string)Core.MenuPage(root, stale)["id"] == "root" && stale.Count == 0);
        var many = Enumerable.Range(0, 19).Select(i => new Core.MenuRow { Id = "i" + i, Type = "button" }).ToList();
        int pageIndex = 7, pageCount;
        var slice = Core.MenuSlice(many, ref pageIndex, out pageCount);
        Check("menu pages", pageCount == 3 && pageIndex == 2 && slice.Count == 3 && slice[0].Id == "i16");
        pageIndex = -4;
        Check("menu first page", Core.MenuSlice(many, ref pageIndex, out pageCount).Count == Core.MenuRows && pageIndex == 0
            && Core.MenuSlice(new List<Core.MenuRow>(), ref pageIndex, out pageCount).Count == 0 && pageCount == 1);

        // Item delivery: arguments, stacks, room.
        Core.ItemGift gift;
        Check("item defaults", Core.ParseItemGift(Cmd(@"{""id"":1,""args"":{""item"":""rifle.ak""}}"), out gift)
            && gift.Item == "rifle.ak" && gift.Amount == 1 && gift.Skin == 0 && !gift.Blueprint && !gift.Drop && gift.Name == null);
        Check("item full args", Core.ParseItemGift(Cmd(@"{""id"":1,""args"":{""item"":"" wood "",""amount"":""2500"",""skin"":1234567890123,""blueprint"":true,""name"":""Gift"",""on_full"":""drop"",""ref"":""o-1""}}"), out gift)
            && gift.Item == "wood" && gift.Amount == 2500 && gift.Skin == 1234567890123UL && gift.Blueprint && gift.Drop && gift.Name == "Gift");
        Check("blueprint flag spellings", Core.ParseItemGift(Cmd(@"{""id"":1,""args"":{""item"":""x"",""blueprint"":1}}"), out gift) && gift.Blueprint
            && Core.ParseItemGift(Cmd(@"{""id"":1,""args"":{""item"":""x"",""blueprint"":false}}"), out gift) && !gift.Blueprint);
        Check("long name is cut", Core.ParseItemGift(Cmd(@"{""id"":1,""args"":{""item"":""x"",""name"":""" + new string('n', 80) + @"""}}"), out gift) && gift.Name.Length == 64);
        foreach (var wrong in new[] { @"{}", @"{""item"":""""}", @"{""item"":""x"",""amount"":0}", @"{""item"":""x"",""amount"":-5}", @"{""item"":""x"",""amount"":""1.5""}",
                     @"{""item"":""x"",""amount"":99999999999}", @"{""item"":""x"",""skin"":""-1""}", @"{""item"":""x"",""skin"":""abc""}", @"{""item"":""x"",""on_full"":""burn""}" })
            Check("item args refused: " + wrong, !Core.ParseItemGift(Cmd(@"{""id"":1,""args"":" + wrong + "}"), out gift));
        Check("stacks", string.Join(",", Core.Stacks(2500, 1000)) == "1000,1000,500" && string.Join(",", Core.Stacks(1000, 1000)) == "1000"
            && string.Join(",", Core.Stacks(3, 1)) == "1,1,1" && string.Join(",", Core.Stacks(5, 0)) == "1,1,1,1,1" && Core.Stacks(1, 64).Single() == 1);
        Check("stack limit", Core.Stacks(Core.MaxItemStacks, 1).Count == Core.MaxItemStacks && Core.Stacks(Core.MaxItemStacks + 1, 1) == null
            && Core.Stacks(int.MaxValue, 1) == null && Core.Stacks(0, 10) == null && Core.Stacks(100000, 1000).Count == 100);
        Check("room", Core.StacksThatFit(3, 5) == 3 && Core.StacksThatFit(3, 2) == 2 && Core.StacksThatFit(3, 0) == 0 && Core.StacksThatFit(3, -1) == 0);
        var full = Core.Outcome.Deferred("inventory_full", 60);
        Core.Finish(new Core.Store(), Cmd(@"{""id"":77,""claim_token"":""c""}"), full, 1);
        Check("inventory_full is retried, not remembered", full.Status == "deferred" && full.RetryIn == 60 && !Core.IsTerminal(full.Reason));

        // Identities and time.
        Check("steam id", Core.IsSteamId("76561198000000001") && !Core.IsSteamId("123") && !Core.IsSteamId(null) && !Core.IsSteamId("7656119800000000x"));
        Check("ban duration", Core.BanDuration(-1, 1000) == 0 && Core.BanDuration(0, 1000) == 0 && Core.BanDuration(1600, 1000) == 600 && Core.BanDuration(900, 1000) == 1);
        long unix;
        Check("iso time", Core.TryParseTime("2026-09-24T12:00:00+00:00", out unix) && unix == 1790251200 && !Core.TryParseTime("soon", out unix));

        // Command parsing: the two samples of the protocol.
        var raw = Cmd(@"{""id"":18,""claim_token"":""4c"",""kind"":""raw"",""command"":""oxide.usergroup add 76561198000000001 vip"",""action"":null,""args"":{},
            ""player"":{""identity"":{""type"":""steam"",""value"":""76561198000000001""},""name"":""Notch""},""require_online"":false,""delay"":0,""expires_at"":null,""attempt"":1}");
        Check("raw parsed", raw.Id == 18 && raw.Kind == "raw" && raw.Text.StartsWith("oxide.usergroup") && raw.PlayerId == "76561198000000001" && raw.ExpiresAt == 0);
        var action = Cmd(@"{""id"":19,""claim_token"":""4d"",""kind"":""action"",""command"":null,""action"":""ban.apply"",
            ""args"":{""reason"":""cheat"",""duration"":3600,""admin"":""Mod"",""ref"":""s-1""},
            ""player"":{""identity"":{""type"":""steam"",""value"":""76561198000000001""},""name"":""P""},""require_online"":true,""delay"":5,""expires_at"":""2026-09-24T12:00:00+00:00""}");
        Check("action parsed", action.Action == "ban.apply" && action.Arg("reason") == "cheat" && action.Long("duration") == 3600 && action.Arg("ref") == "s-1"
            && action.RequireOnline && action.Delay == 5 && action.ExpiresAt == 1790251200 && action.Arg("missing") == null);
        Check("foreign identity ignored", Cmd(@"{""id"":1,""player"":{""identity"":{""type"":""minecraft"",""value"":""069a79f4-44e9-4726-a5be-fca90e38aaf5""}}}").PlayerId == null);
        Check("no id → skipped", Core.ParseCommand(new JObject()) == null);
        Check("decimal amount", Cmd(@"{""id"":2,""args"":{""amount"":""12.50""}}").Double("amount") == 12.5 && Cmd(@"{""id"":2,""args"":{""amount"":12.5}}").Double("amount") == 12.5);

        // Queue: delay, expiry, dedupe.
        var store = new Core.Store();
        Check("queued", Core.Receive(store, action, 1000) == Core.Receipt.Queued);
        action.ExpiresAt = 0;
        Check("delay holds", Core.TakeDue(store, 1004).Count == 0 && Core.TakeDue(store, 1005).Count == 1 && store.Queue.Count == 0);
        Core.Finish(store, action, Core.Outcome.Offline, 1005);
        Check("online-only deferral has no pause", store.Acks.Last().Status == "deferred" && store.Acks.Last().RetryIn == null && !store.Done.ContainsKey(19));
        Core.Finish(store, raw, Core.Outcome.Offline, 1005);
        Check("plain deferral pauses", store.Acks.Last().RetryIn == 60);
        Core.Finish(store, raw, Core.Outcome.Failed("boom"), 1005);
        Check("plain failure is not remembered", !store.Done.ContainsKey(18));
        Core.Finish(store, raw, Core.Outcome.Done, 1005);
        store.Acks.Clear();
        var again = Cmd(@"{""id"":18,""claim_token"":""new"",""kind"":""raw"",""command"":""x""}");
        Check("re-delivered id is answered done, not run", Core.Receive(store, again, 2000) == Core.Receipt.Duplicate && store.Queue.Count == 0
            && store.Acks.Single().Status == "done" && store.Acks.Single().ClaimToken == "new");

        var expired = Cmd(@"{""id"":30,""claim_token"":""a"",""kind"":""raw"",""command"":""x"",""expires_at"":""2026-09-24T12:00:00+00:00""}");
        Core.Receive(store, expired, 1790251100);
        Check("expired is never run", Core.TakeDue(store, 1790251200).Count == 0 && store.Acks.Last().Reason == "expired" && store.Done.ContainsKey(30));
        Check("unsupported is final", Core.IsTerminal(Core.Outcome.Unsupported.Reason) && Core.Outcome.Unsupported.Status == "failed");

        var waiting = Cmd(@"{""id"":31,""claim_token"":""a"",""kind"":""raw"",""command"":""x"",""delay"":600}");
        Core.Receive(store, waiting, 1000);
        Check("second delivery keeps one copy with the new token", Core.Receive(store, Cmd(@"{""id"":31,""claim_token"":""b"",""kind"":""raw"",""command"":""x""}"), 1100) == Core.Receipt.AlreadyQueued
            && store.Queue.Count == 1 && store.Queue[0].ClaimToken == "b");

        Check("dedupe kept for 24 h", !Core.Prune(store, 1005 + Core.DedupeSeconds) && store.Done.ContainsKey(18));
        Check("dedupe dropped after 24 h", Core.Prune(store, 1006 + Core.DedupeSeconds) && !store.Done.ContainsKey(18));

        // The data file survives a round trip.
        store.GroupUntil[Core.GroupKey("76561198000000001", "VIP")] = 500;
        store.Events = new List<JObject>
        {
            Core.Event("player.stats", "s-1-76561198000000001-1", 1, "76561198000000001", null, new JObject { ["counters"] = new JObject { ["built"] = 2 } }),
            Core.Event("chat.report", "e-2", 1, "76561198000000001", "R", new JObject { ["recent_chat"] = new JArray(new JObject { ["at"] = "2026-09-21T14:13:20Z", ["text"] = "ez" }) }),
        };
        var restored = JsonConvert.DeserializeObject<Core.Store>(JsonConvert.SerializeObject(store));
        Check("store round trip", restored.Queue.Single().Id == 31 && restored.Done.Count == store.Done.Count && restored.Acks.Count == store.Acks.Count
            && restored.Events.Count == 2 && restored.Events.Select(e => e.ToString(Formatting.None)).SequenceEqual(store.Events.Select(e => e.ToString(Formatting.None))));
        var grant = Cmd(@"{""id"":40,""action"":""group.add"",""args"":{""group"":""vip"",""expires_at"":""2026-09-24T15:00:00+03:00""},""delay"":60}");
        long until;
        Check("term from the site", Core.TryParseTime(grant.Arg("expires_at"), out until) && until == 1790251200);
        var reread = JsonConvert.DeserializeObject<Core.Command>(JsonConvert.SerializeObject(grant));
        Check("term survives the data file", Core.TryParseTime(reread.Arg("expires_at"), out until) && until == 1790251200);
        Check("group expiry", Core.ExpiredGroups(restored, 499).Count == 0 && Core.ExpiredGroups(restored, 500).Single() == "76561198000000001|vip");

        // Sync body.
        var acks = new List<Core.Ack> { new Core.Ack { Id = 17, ClaimToken = "9f", Status = "done" } };
        var sync = Core.BuildSync(Core.Platform("Oxide", "FluteRustConnect/0.1.0", new[] { "raw", "player.kick" }, Enumerable.Range(0, 300).Select(i => "g" + i)),
            3600, 100, new JObject(), new JArray(), acks, new[] { Core.Event("player.join", "e-1", 1790000000, "76561198000000001", "P", null) });
        Check("sync shape", (bool)sync["full"] && (string)sync["platform"]["game"] == "rust" && (bool)sync["platform"]["capabilities"]["link"]
            && (int)sync["platform"]["capabilities"]["menu"]["max_items_per_page"] == Core.MenuRows && !(bool)sync["platform"]["capabilities"]["menu"]["images"] && ((JArray)sync["platform"]["capabilities"]["groups"]).Count == 200
            && sync["acks"][0].ToString(Formatting.None) == @"{""id"":17,""claim_token"":""9f"",""status"":""done""}"
            && (string)sync["events"][0]["identity"]["type"] == "steam" && sync["events"][0]["data"].Type == JTokenType.Object);

        // Events: batches of 100, an unanswered batch goes out again unchanged.
        var buffer = new Core.EventBuffer();
        for (var i = 0; i < 250; i++) buffer.Add(Core.Event("player.death", "e-" + i, 1, null, null, null));
        var first = buffer.Batch();
        Check("batch is 100", first.Count == 100 && buffer.Count == 250);
        Check("unanswered batch is resent as is", ReferenceEquals(buffer.Batch(), first));
        buffer.Confirm();
        var second = buffer.Batch();
        Check("next batch follows", (string)second[0]["id"] == "e-100" && buffer.Count == 150);
        buffer.Confirm(); buffer.Batch(); buffer.Confirm();
        Check("buffer drains", buffer.Count == 0 && buffer.Batch().Count == 0);
        for (var i = 0; i < 150; i++) buffer.Add(Core.Event("player.join", "u-" + i, 1, null, null, null));
        buffer.Batch();
        var unsent = buffer.Drain();
        Check("unload takes the batch in flight and the rest, in order", unsent.Count == 150 && (string)unsent[0]["id"] == "u-0" && (string)unsent[149]["id"] == "u-149" && buffer.Count == 0);

        // Player statistics: deltas per player, cut into events with ids fixed by the span.
        var p1 = "76561198000000001";
        var p2 = "76561198000000002";
        var stats = new Core.StatsBook();
        stats.Add(p1, "animals", 1);
        stats.Add(p1, "gathered", 1500);
        stats.Add(p1, "animals", 2);
        stats.Add(p1, "shots", 0);
        stats.Add(p1, "hits", -3);
        stats.Add(p2, "built", 4);
        var cut = stats.Cut("19a2b3c4", 1790000000, null);
        Check("one event per player who did something", cut.Count == 2);
        Check("player.stats exactly as the protocol shows it", cut[0].ToString(Formatting.None)
            == @"{""type"":""player.stats"",""id"":""s-19a2b3c4-76561198000000001-1"",""at"":1790000000,""identity"":{""type"":""steam"",""value"":""76561198000000001""},""data"":{""counters"":{""animals"":3,""gathered"":1500}}}");
        Check("counters are positive integers only", cut.All(e => ((JObject)e["data"]["counters"]).Properties().All(p => p.Value.Type == JTokenType.Integer && (long)p.Value > 0)));
        Check("nothing moved, nothing sent", stats.Cut("19a2b3c4", 1790000060, null).Count == 0);
        stats.Add(p2, "crafted", 1);
        var next = stats.Cut("19a2b3c4", 1790000060, null);
        Check("only the player who changed, as the next span", next.Count == 1 && (string)next[0]["id"] == "s-19a2b3c4-76561198000000002-2"
            && next[0]["data"]["counters"].ToString(Formatting.None) == @"{""crafted"":1}");
        stats.Add(p1, "helis", 1);
        stats.Add(p2, "apcs", 1);
        var quit = stats.Cut("19a2b3c4", 1790000090, p1);
        Check("a player who leaves is cut alone", quit.Count == 1 && (string)quit[0]["id"] == "s-19a2b3c4-76561198000000001-2"
            && stats.Cut("19a2b3c4", 1790000090, p1).Count == 0 && (string)stats.Cut("19a2b3c4", 1790000120, null).Single()["id"] == "s-19a2b3c4-76561198000000002-3");
        stats.Add(p1, "gathered", Core.StatsBook.MaxCounter);
        stats.Add(p1, "gathered", 5);
        Check("a counter stays below 10^9", (long)stats.Cut("r", 1, null).Single()["data"]["counters"]["gathered"] == 999999999);

        // Player reports: the chat ring, the limits and the chat.report data.
        var book = new Core.ReportBook();
        var t0 = 1790000000L;
        book.Chat(p1, "not about the suspect", false, t0);
        book.Chat(p2, "too old", false, t0 - 300);
        book.Chat(p2, "  ez  ", false, t0);
        book.Chat(p2, "   ", false, t0);
        book.Chat(p2, new string('x', 199) + "\uD83D\uDE00tail", true, t0 + 2);
        var report = book.Report(p2, "Suspect", "cheat", "Procedural Map", t0 + 10);
        Check("chat.report data", report.ToString(Formatting.None) == @"{""target"":{""type"":""steam"",""value"":""76561198000000002""},""target_name"":""Suspect"",""reason"":""cheat"",""recent_chat"":[{""at"":""2026-09-21T14:13:20Z"",""text"":""ez"",""team"":false},{""at"":""2026-09-21T14:13:22Z"",""text"":""" + new string('x', 199) + @""",""team"":true}],""map"":""Procedural Map""}");
        Check("no match keys in Rust", report["match_id"] == null && report["round"] == null && report["tick"] == null);
        Check("lines older than 5 minutes are not sent", book.Report(p2, "S", "x", null, t0 + 2 + Core.ReportBook.ChatSeconds)["recent_chat"].Count() == 0);
        for (var i = 1; i <= 15; i++) book.Chat(p1, "line " + i, false, t0);
        var ring = (JArray)book.Report(p1, "A", "abuse", null, t0)["recent_chat"];
        Check("only the last 10 lines, oldest first; no map when unknown", ring.Count == 10 && (string)ring[0]["text"] == "line 6" && (string)ring[9]["text"] == "line 15"
            && book.Report(p1, "A", "abuse", "", t0)["map"] == null);
        book.Chat(p1, "/link SECRET", false, t0);
        Check("chat commands are not kept", !book.Report(p1, "A", "abuse", null, t0)["recent_chat"].Any(l => ((string)l["text"]).StartsWith("/")));
        book.Forget(p1);
        Check("chat is dropped on disconnect", book.Report(p1, "A", "abuse", null, t0)["recent_chat"].Count() == 0);
        book.ChatLines = 0;
        book.Chat(p1, "hi", false, t0);
        Check("no chat kept when switched off", book.Report(p1, "A", "abuse", null, t0)["recent_chat"].Count() == 0);

        var limits = new Core.ReportBook();
        bool same;
        string p3 = "76561198000000003", p4 = "76561198000000004", p5 = "76561198000000005";
        Check("first report goes", limits.Wait(p1, p2, t0, out same) == 0);
        limits.Sent(p1, p2, t0);
        Check("same target held 5 minutes", limits.Wait(p1, p2, t0 + 299, out same) == 1 && same);
        Check("another target goes", limits.Wait(p1, p3, t0 + 299, out same) == 0);
        limits.Sent(p1, p3, t0 + 299);
        limits.Sent(p1, p4, t0 + 299);
        Check("the fourth in 10 minutes is held until the first leaves the window", limits.Wait(p1, p5, t0 + 300, out same) == 300 && !same);
        Check("the limit is per reporter", limits.Wait(p2, p5, t0 + 300, out same) == 0);
        Check("after the window it goes again", limits.Wait(p1, p2, t0 + 600, out same) == 0);
        limits.Sent(p2, p1, t0);
        limits.Sent(p2, p1, t0 + 400);
        Check("only reports really sent count", limits.Wait(p2, p3, t0 + 400, out same) == 0 && limits.Wait(p2, p1, t0 + 401, out same) == 299 && same);

        // Echo of our own sanctions.
        var echo = new Core.EchoBook();
        string reference;
        Check("unknown change is news", !echo.Take("1", "ban", "issued", 100, out reference));
        echo.Mark("1", "ban", "issued", "s-1", 100);
        Check("ours with ref → confirm with ref", echo.Take("1", "ban", "issued", 110, out reference) && reference == "s-1");
        Check("mark is used once", !echo.Take("1", "ban", "issued", 111, out reference));
        echo.Mark("1", "ban", "lifted", null, 100);
        Check("ours without ref → silent", echo.Take("1", "ban", "lifted", 130, out reference) && reference == null);
        echo.Mark("1", "ban", "issued", "s-2", 100);
        Check("after 30 s it is news again", !echo.Take("1", "ban", "issued", 131, out reference) && reference == null);

        // Console blacklist.
        var rules = new[] { "quit", "rcon.", "ownerid" };
        Check("blacklist", Core.FindBlocked("say hi; QUIT", rules) == "quit" && Core.FindBlocked("\"rcon.password\"\tx", rules) == "rcon."
            && Core.FindBlocked("global.quit", rules) == "quit" && Core.FindBlocked("Global.OwnerId 7656 x", rules) == "ownerid"
            && Core.FindBlocked("quit\r", rules) == "quit" && Core.FindBlocked("quit\v", rules) == "quit"
            && Core.FindBlocked("say x\0quit", rules) == null && Core.FindBlocked("ownerid\u000b7656", rules) == "ownerid"
            && Core.FindBlocked("rcon.password\u000bfoo", rules) == "rcon." && Core.FindBlocked("\fquit\u007f", rules) == "quit"
            && Core.FindBlocked("quitter 1", rules) == null && Core.FindBlocked("oxide.grant user 1 vip", rules) == null);

        // Replies and backoff.
        var ok = Core.ParseReply(200, @"{""data"":{""next_sync"":5,""commands"":[]},""meta"":{},""errors"":[]}");
        var bad = Core.ParseReply(422, @"{""data"":null,""errors"":[{""code"":""link_code_invalid"",""message"":""x""}]}");
        Check("replies", ok.Ok && (int)ok.Data["next_sync"] == 5 && !bad.Ok && bad.Error == "link_code_invalid"
            && !Core.ParseReply(0, null).Ok && !Core.ParseReply(502, "<html>").Ok && !Core.ParseReply(200, "[]x").Ok);
        Check("backoff", Core.Backoff(1, 300, 0) == 1 && Core.Backoff(1, 300, 1) == 2 && Core.Backoff(4, 300, 1) == 16 && Core.Backoff(50, 300, 1) == 300 && Core.Backoff(50, 300, 0) == 150);

        Console.WriteLine($"{_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }
}
