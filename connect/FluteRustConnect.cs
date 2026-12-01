using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Libraries;
using Oxide.Core.Libraries.Covalence;
using Oxide.Game.Rust.Cui;

namespace Oxide.Plugins
{
    [Info("Flute Rust Connect", "Flute CMS", "1.0.0")]
    [Description("Connects the server to a Flute CMS site: deliveries, groups, bans, account linking")]
    public class FluteRustConnect : CovalencePlugin
    {
        private const string PluginVersion = "1.0.0";
        private const string DataFile = "FluteRustConnect";

        private Configuration _config;
        private Core.Store _store;
        private bool _dirty;

        private readonly Core.EventBuffer _events = new Core.EventBuffer();
        private readonly Core.EchoBook _echo = new Core.EchoBook();
        private readonly Core.StatsBook _stats = new Core.StatsBook();
        private readonly Core.ReportBook _reportBook = new Core.ReportBook();
        private readonly Dictionary<string, long> _joinedAt = new Dictionary<string, long>();
        private readonly Dictionary<string, long> _cooldown = new Dictionary<string, long>();
        private readonly string _eventPrefix = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString("x");
        private long _eventSeq;

        private bool _inFlight;
        private long _sentAt;
        private long _nextSyncAt;
        private int _failures;
        private long _lastTimestamp;
        private long _lastSyncOk;
        private string _lastError;
        private int _serverId;
        private bool _newSave;
        private int _ticks;
        private IPlayer _setupCaller;
        private string _envToken;
        private string _envUrl;

        private string Token => _envToken ?? _config.Token;

        // An environment token goes only to an environment URL: whoever edits the config or runs a command must not redirect it.
        private string Url => _envToken != null ? _envUrl : _config.Url;
        private bool Ready => !string.IsNullOrEmpty(Url) && !string.IsNullOrEmpty(Token) && Core.CheckUrl(Url, _config.AllowInsecureHttp) == null;

        #region Configuration and phrases

        private class Configuration
        {
            [JsonProperty("Site URL")]
            public string Url = "";

            [JsonProperty("Server token")]
            public string Token = "";

            [JsonProperty("Allow an http:// site URL")]
            public bool AllowInsecureHttp = false;

            [JsonProperty("Allow raw console commands from the site")]
            public bool AllowRaw = false;

            // Replace: by default Json.NET adds the file's entries to the defaults instead of replacing them.
            [JsonProperty("Console commands the site may never run", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> Blacklist = new List<string> { "quit", "restart", "rcon.", "ownerid", "moderatorid", "removeowner", "removemoderator" };

            [JsonProperty("Groups the site may never grant", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> ProtectedGroups = new List<string> { "admin" };

            [JsonProperty("Link command")]
            public string LinkCommand = "link";

            [JsonProperty("Login command")]
            public string LoginCommand = "login";

            [JsonProperty("Menu command")]
            public string MenuCommand = "flute";

            [JsonProperty("Settings command")]
            public string SettingsCommand = "settings";

            [JsonProperty("Balance command")]
            public string BalanceCommand = "balance";

            [JsonProperty("Player reports")]
            public bool Reports = true;

            [JsonProperty("Report command")]
            public string ReportCommand = "report";

            // The code is what the site receives; the label is shown in the player's language, English when there is none.
            [JsonProperty("Report reasons (code → label by language)", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, Dictionary<string, string>> ReportReasons = new Dictionary<string, Dictionary<string, string>>
            {
                ["cheat"] = new Dictionary<string, string> { ["en"] = "Cheats: wallhack, ESP", ["ru"] = "Читы: wallhack, ESP", ["uk"] = "Чити: wallhack, ESP" },
                ["aim"] = new Dictionary<string, string> { ["en"] = "Aimbot", ["ru"] = "Аимбот", ["uk"] = "Аімбот" },
                ["abuse"] = new Dictionary<string, string> { ["en"] = "Insults, toxic chat", ["ru"] = "Оскорбления, токсичность", ["uk"] = "Образи, токсичність" },
                ["grief"] = new Dictionary<string, string> { ["en"] = "Griefing, killing teammates", ["ru"] = "Гриф, убийство своих", ["uk"] = "Гриф, вбивство своїх" },
                ["other"] = new Dictionary<string, string> { ["en"] = "Other", ["ru"] = "Другое", ["uk"] = "Інше" },
            };

            [JsonProperty("Seconds between two reports on the same player")]
            public int ReportSameTargetSeconds = 300;

            [JsonProperty("Reports one player may send per window")]
            public int ReportMax = 3;

            [JsonProperty("Report window, seconds")]
            public int ReportWindowSeconds = 600;

            [JsonProperty("Chat lines of the reported player sent with a report (0-10)")]
            public int ReportChatLines = 10;

            [JsonProperty("Economy plugin by currency (empty key = no currency named)", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, string> Economy = new Dictionary<string, string>
            {
                [""] = "Economics",
                ["economics"] = "Economics",
                ["rp"] = "ServerRewards",
            };

            [JsonProperty("Report player deaths")]
            public bool Deaths = true;

            [JsonProperty("Report player statistics")]
            public bool Stats = true;
        }

        protected override void LoadDefaultConfig() => _config = new Configuration();

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                _config = Config.ReadObject<Configuration>() ?? new Configuration();
            }
            catch (Exception)
            {
                LogError("The config file is not valid JSON; running on defaults until it is fixed");
                _config = new Configuration();
                return;
            }

            SaveConfig();
        }

        protected override void SaveConfig() => Config.WriteObject(_config, true);

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Prefix"] = "<color=#5b9bd5>[Flute]</color>",
                ["NoPermission"] = "This command is for server admins.",
                ["NotConfigured"] = "The server is not connected to the site yet.",
                ["Cooldown"] = "Please wait a few seconds.",
                ["LinkUsage"] = "Usage: /{0} CODE — get the code on the site: Profile → Settings → Linked accounts.",
                ["LinkAlready"] = "This game account is already linked to {0}.",
                ["LinkInvalid"] = "The code is wrong, expired or already used.",
                ["LinkTaken"] = "This game account belongs to another site account.",
                ["NotLinked"] = "Your game account is not linked to the site. Use /{0} CODE.",
                ["LoginUrl"] = "One-time sign-in link (valid for {1} min): {0}",
                ["SiteError"] = "The site is not answering. Try again later.",
                ["Banned"] = "You are banned: {0}",
                ["Gagged"] = "Your chat is blocked: {0}",
                ["Ungagged"] = "Your chat is unblocked.",
                ["InventoryFull"] = "No room for your delivery: free {0} more inventory slot(s). It will arrive by itself once there is room.",
                ["Balance"] = "Balance: {0}",
                ["MenuDisabled"] = "The menu is switched off on this server.",
                ["MenuEmpty"] = "The menu is empty.",
                ["MenuBack"] = "Back",
                ["MenuClose"] = "Close",
                ["MenuYes"] = "Yes",
                ["MenuNo"] = "No",
                ["MenuOn"] = "on",
                ["MenuOff"] = "off",
                ["MenuLink"] = "The link is in your chat and in the F1 console. You can also copy it here:",
                ["LinkSent"] = "Link: {0}",
                ["ReportWho"] = "Who do you want to report?",
                ["ReportWhy"] = "Report {0} for…",
                ["ReportNobody"] = "There's nobody else on the server to report.",
                ["ReportNoMatch"] = "No player on the server matches \"{0}\".",
                ["ReportSent"] = "Your report on {0} went to the moderators. Thanks!",
                ["ReportSame"] = "You've already reported this player. Try again in {0} min.",
                ["ReportMany"] = "Too many reports. Try again in {0} min.",
                ["ReportGone"] = "That player has left the server.",
            }, this);

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Prefix"] = "<color=#5b9bd5>[Flute]</color>",
                ["NoPermission"] = "Команда только для администраторов сервера.",
                ["NotConfigured"] = "Сервер ещё не подключён к сайту.",
                ["Cooldown"] = "Подождите несколько секунд.",
                ["LinkUsage"] = "Использование: /{0} КОД — код выдаётся на сайте: Профиль → Настройки → Привязанные аккаунты.",
                ["LinkAlready"] = "Этот игровой аккаунт уже привязан к {0}.",
                ["LinkInvalid"] = "Код неверный, истёк или уже использован.",
                ["LinkTaken"] = "Этот игровой аккаунт принадлежит другому аккаунту сайта.",
                ["NotLinked"] = "Игровой аккаунт не привязан к сайту. Используйте /{0} КОД.",
                ["LoginUrl"] = "Одноразовая ссылка для входа (действует {1} мин): {0}",
                ["SiteError"] = "Сайт не отвечает. Попробуйте позже.",
                ["Banned"] = "Вы забанены: {0}",
                ["Gagged"] = "Ваш чат заблокирован: {0}",
                ["Ungagged"] = "Ваш чат разблокирован.",
                ["InventoryFull"] = "Для вашей выдачи нет места: освободите ещё слотов в инвентаре: {0}. Она придёт сама, когда место появится.",
                ["Balance"] = "Баланс: {0}",
                ["MenuDisabled"] = "Меню на этом сервере выключено.",
                ["MenuEmpty"] = "Меню пусто.",
                ["MenuBack"] = "Назад",
                ["MenuClose"] = "Закрыть",
                ["MenuYes"] = "Да",
                ["MenuNo"] = "Нет",
                ["MenuOn"] = "вкл",
                ["MenuOff"] = "выкл",
                ["MenuLink"] = "Ссылка отправлена в чат и в консоль F1. Её можно скопировать и здесь:",
                ["LinkSent"] = "Ссылка: {0}",
                ["ReportWho"] = "На кого жалуетесь?",
                ["ReportWhy"] = "Жалоба на {0}: причина",
                ["ReportNobody"] = "Жаловаться не на кого: на сервере больше никого нет.",
                ["ReportNoMatch"] = "Игрока «{0}» на сервере нет.",
                ["ReportSent"] = "Жалоба на {0} ушла модераторам. Спасибо!",
                ["ReportSame"] = "Вы уже жаловались на этого игрока. Снова можно через {0} мин.",
                ["ReportMany"] = "Слишком много жалоб. Попробуйте через {0} мин.",
                ["ReportGone"] = "Этот игрок уже вышел с сервера.",
            }, this, "ru");

            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Prefix"] = "<color=#5b9bd5>[Flute]</color>",
                ["NoPermission"] = "Команда лише для адміністраторів сервера.",
                ["NotConfigured"] = "Сервер ще не підключено до сайту.",
                ["Cooldown"] = "Зачекайте кілька секунд.",
                ["LinkUsage"] = "Використання: /{0} КОД — код видається на сайті: Профіль → Налаштування → Прив'язані акаунти.",
                ["LinkAlready"] = "Цей ігровий акаунт уже прив'язано до {0}.",
                ["LinkInvalid"] = "Код неправильний, прострочений або вже використаний.",
                ["LinkTaken"] = "Цей ігровий акаунт належить іншому акаунту сайту.",
                ["NotLinked"] = "Ігровий акаунт не прив'язано до сайту. Використайте /{0} КОД.",
                ["LoginUrl"] = "Одноразове посилання для входу (діє {1} хв): {0}",
                ["SiteError"] = "Сайт не відповідає. Спробуйте пізніше.",
                ["Banned"] = "Вас забанено: {0}",
                ["Gagged"] = "Ваш чат заблоковано: {0}",
                ["Ungagged"] = "Ваш чат розблоковано.",
                ["InventoryFull"] = "Для вашої видачі немає місця: звільніть ще слотів в інвентарі: {0}. Вона прийде сама, щойно місце з'явиться.",
                ["Balance"] = "Баланс: {0}",
                ["MenuDisabled"] = "Меню на цьому сервері вимкнено.",
                ["MenuEmpty"] = "Меню порожнє.",
                ["MenuBack"] = "Назад",
                ["MenuClose"] = "Закрити",
                ["MenuYes"] = "Так",
                ["MenuNo"] = "Ні",
                ["MenuOn"] = "увімк",
                ["MenuOff"] = "вимк",
                ["MenuLink"] = "Посилання надіслано в чат і в консоль F1. Його можна скопіювати й тут:",
                ["LinkSent"] = "Посилання: {0}",
                ["ReportWho"] = "На кого скаржитеся?",
                ["ReportWhy"] = "Скарга на {0}: причина",
                ["ReportNobody"] = "Скаржитися нема на кого: на сервері більше нікого немає.",
                ["ReportNoMatch"] = "Гравця «{0}» на сервері немає.",
                ["ReportSent"] = "Скаргу на {0} передано модераторам. Дякуємо!",
                ["ReportSame"] = "Ви вже скаржилися на цього гравця. Знову можна через {0} хв.",
                ["ReportMany"] = "Забагато скарг. Спробуйте через {0} хв.",
                ["ReportGone"] = "Цей гравець уже вийшов із сервера.",
            }, this, "uk");
        }

        private string Phrase(string key, string playerId, params object[] args)
        {
            var text = lang.GetMessage(key, this, playerId);
            return args.Length > 0 ? string.Format(text, args) : text;
        }

        private void Tell(IPlayer player, string key, params object[] args)
        {
            if (player.IsServer) player.Reply(Phrase(key, null, args));
            else player.Message(Phrase(key, player.Id, args), Phrase("Prefix", player.Id));
        }

        #endregion

        #region Lifecycle

        private void Init()
        {
            try
            {
                _store = Interface.Oxide.DataFileSystem.ReadObject<Core.Store>(DataFile);
            }
            catch (Exception)
            {
                LogWarning("The data file is damaged and was reset; commands delivered in the last 24 hours may run again");
            }

            if (_store == null) _store = new Core.Store();
            // Events left unsent by the last unload go out again with their ids, so the site takes each once.
            foreach (var ev in _store.Events) _events.Add(ev);
            if (_store.Events.Count > 0)
            {
                _store.Events.Clear();
                _dirty = true;
            }

            if (!_config.Deaths) Unsubscribe(nameof(OnPlayerDeath));
            if (!_config.Stats) foreach (var hook in StatsHooks) Unsubscribe(hook);
            AddCovalenceCommand(_config.LinkCommand, nameof(CmdLink));
            AddCovalenceCommand(_config.LoginCommand, nameof(CmdLogin));
            AddCovalenceCommand(_config.MenuCommand, nameof(CmdMenu));
            AddCovalenceCommand(_config.SettingsCommand, nameof(CmdSettings));
            AddCovalenceCommand(_config.BalanceCommand, nameof(CmdBalance));
            if (_config.Reports) AddCovalenceCommand(_config.ReportCommand, nameof(CmdReport));
            else Unsubscribe(nameof(OnPlayerChat));
            _reportBook.ChatLines = Math.Max(0, Math.Min(_config.ReportChatLines, Core.ReportBook.MaxChatLines));
            _reportBook.SameTargetSeconds = _config.ReportSameTargetSeconds;
            _reportBook.MaxReports = _config.ReportMax;
            _reportBook.WindowSeconds = _config.ReportWindowSeconds;

            var env = Environment.GetEnvironmentVariable("FLUTE_SERVER_TOKEN");
            if (!string.IsNullOrWhiteSpace(env)) _envToken = env.Trim();
            var envUrl = Environment.GetEnvironmentVariable("FLUTE_SITE_URL");
            if (!string.IsNullOrWhiteSpace(envUrl)) _envUrl = envUrl.Trim().TrimEnd('/');
        }

        private void OnServerInitialized()
        {
            var now = Now();
            foreach (var player in players.Connected) _joinedAt[player.Id] = now;

            if (_newSave)
            {
                _newSave = false;
                AddEvent("wipe", null, null, new JObject
                {
                    ["map"] = ConVar.Server.level,
                    ["seed"] = World.Seed,
                    ["size"] = World.Size,
                });
            }

            if (_envToken != null && _envUrl == null)
                LogWarning("FLUTE_SERVER_TOKEN is set but FLUTE_SITE_URL is not: the environment token is only sent to a URL from the environment. Not connecting.");
            else if (!string.IsNullOrEmpty(Url) && Core.CheckUrl(Url, _config.AllowInsecureHttp) != null)
                LogWarning($"Not connecting to {Url}: {Core.CheckUrl(Url, _config.AllowInsecureHttp)}");
            else if (!Ready) LogWarning("Not connected to a site yet. Run in the server console: flute.setup <site url> <server token>");
            timer.Every(1f, Tick);
        }

        private void OnNewSave(string filename) => _newSave = true;

        private void OnServerSave()
        {
            if (_failures == 0) CutStats(null);
            SaveStore();
        }

        private void Unload()
        {
            CloseAllMenus();
            CutStats(null);
            _store.Events = _events.Drain();
            _dirty = true;
            SaveStore();
        }

        private void SaveStore()
        {
            if (!_dirty) return;
            _dirty = false;
            Interface.Oxide.DataFileSystem.WriteObject(DataFile, _store);
        }

        private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        #endregion

        #region Sync loop

        private void Tick()
        {
            if (!Ready) return;

            var now = Now();
            RunDue(now);
            if (++_ticks % 30 == 0) ExpireGroups(now);
            // While the site is down the deltas keep adding up in memory instead of filling the event buffer.
            if (_ticks % 60 == 0 && _failures == 0) CutStats(null);

            // A request whose callback never came must not stop the loop for good.
            if (_inFlight && now - _sentAt > 90) _inFlight = false;
            if (!_inFlight && now >= _nextSyncAt) Sync();

            SaveStore();
        }

        private void SyncSoon(int seconds = 1)
        {
            var soon = Now() + seconds;
            if (_nextSyncAt > soon) _nextSyncAt = soon;
        }

        private void Sync()
        {
            var acks = _store.Acks.Take(Core.BatchSize).ToList();
            var body = Core.BuildSync(BuildPlatform(), (long)UnityEngine.Time.realtimeSinceStartup, server.MaxPlayers,
                BuildMetrics(), BuildPlayers(), acks, _events.Batch());

            _inFlight = true;
            _sentAt = Now();
            Request("POST", "/sync", body, reply =>
            {
                _inFlight = false;
                if (reply.Ok) OnSynced(reply.Data, acks);
                else OnSyncFailed(reply);
            });
        }

        private void OnSynced(JObject data, List<Core.Ack> sentAcks)
        {
            var now = Now();
            _failures = 0;
            _lastSyncOk = now;
            _lastError = null;
            _serverId = data.Value<int?>("server_id") ?? 0;

            _events.Confirm();
            if (sentAcks.Count > 0)
            {
                _store.Acks.RemoveAll(sentAcks.Contains);
                _dirty = true;
            }

            var commands = data["commands"] as JArray;
            if (commands != null)
            {
                foreach (var item in commands.OfType<JObject>())
                {
                    var command = Core.ParseCommand(item);
                    if (command == null) continue;
                    Core.Receive(_store, command, now);
                    _dirty = true;
                }
            }

            _menuEnabled = data.Value<bool?>("menu_enabled") ?? true;
            if (!_menuEnabled) CloseAllMenus();
            var menuVersion = data.Value<string>("menu_version");
            if (menuVersion != null && menuVersion != _menuVersion)
            {
                _menuVersion = menuVersion;
                DropMenus(null);
            }

            if (Core.Prune(_store, now)) _dirty = true;
            RunDue(now);
            // Executed ids go to disk before anything else can fail: a crash here must not run them twice.
            SaveStore();

            var next = Math.Max(2, Math.Min(120, data.Value<int?>("next_sync") ?? 10));
            if (_events.Count > 0 || _store.Acks.Count > 0) next = 2;
            _nextSyncAt = now + next;

            if (_setupCaller != null)
            {
                _setupCaller.Reply($"Connected to {Url} (server #{_serverId})");
                _setupCaller = null;
            }
        }

        private void OnSyncFailed(Core.Reply reply)
        {
            _failures++;
            var delay = Core.Backoff(_failures, 300, Oxide.Core.Random.Range(0f, 1f));

            if (reply.Code == 429)
            {
                // The site's limits are per minute and webrequest hides Retry-After: a full window is always enough.
                delay = Math.Max(delay, 60);
            }
            else if (reply.Code >= 400 && reply.Code < 500)
            {
                // The site refused this exact request: sending the same events again would loop forever.
                if (reply.Code != 401) _events.Confirm();
                delay = Math.Max(delay, 60);
            }

            _nextSyncAt = Now() + (long)Math.Ceiling(delay);
            _lastError = reply.Error == "unauthorized" ? "the site did not accept the key — reset the token in the admin panel and run flute.setup again"
                : reply.Error == "invalid_signature" ? "the signature was rejected — check the server clock (±60 s)"
                : reply.Error == "unsigned_answer" ? "the site did not sign its answer — it did not come from the site, or the site needs updating; nothing from it was run"
                : reply.Error == "bad_answer_signature" ? "the answer's signature is wrong — it did not come from the site, or the token differs; nothing from it was run"
                : reply.Code == 0 && reply.Error == null ? "the site is unreachable"
                : $"{reply.Error ?? "http_" + reply.Code}: {reply.Message}";

            if (_failures == 1 || _failures % 10 == 0) LogWarning($"Sync failed ({_lastError}); next try in {delay:0} s");

            if (_setupCaller != null)
            {
                _setupCaller.Reply($"Connection failed: {_lastError}");
                _setupCaller = null;
            }
        }

        private JObject BuildPlatform()
        {
#if CARBON
            var software = "Carbon";
#else
            var software = "Oxide " + OxideMod.Version;
#endif
            return Core.Platform(software + " / Rust " + server.Version, "FluteRustConnect/" + PluginVersion,
                Actions(), Core.Grantable(permission.GetGroups(), _config.ProtectedGroups, g => permission.GetGroupPermissions(g, true)));
        }

        private JObject BuildMetrics()
        {
            var metrics = new JObject
            {
                ["map"] = ConVar.Server.level,
                ["hostname"] = server.Name,
                ["version"] = server.Version,
                ["seed"] = World.Seed,
                ["world_size"] = World.Size,
                ["wipe_at"] = new DateTimeOffset(SaveRestore.SaveCreatedTime.ToUniversalTime()).ToUnixTimeSeconds(),
                ["fps"] = Performance.report.frameRate,
                ["tps"] = Performance.report.frameRate,
                ["entities"] = BaseNetworkable.serverEntities.Count,
                ["sleepers"] = BasePlayer.sleepingPlayerList.Count,
            };

            var queue = ServerMgr.Instance != null ? ServerMgr.Instance.connectionQueue : null;
            if (queue != null)
            {
                metrics["queued"] = queue.Queued;
                metrics["joining"] = queue.Joining;
            }

            return metrics;
        }

        private JArray BuildPlayers()
        {
            var list = new JArray();
            foreach (var player in players.Connected)
            {
                if (!Core.IsSteamId(player.Id)) continue;
                list.Add(new JObject
                {
                    ["identity"] = Core.Steam(player.Id),
                    ["name"] = player.Name,
                    ["ping"] = player.Ping,
                    ["groups"] = new JArray(permission.GetUserGroups(player.Id)),
                });
            }

            return list;
        }

        #endregion

        #region HTTP

        private void Request(string method, string path, JObject body, Action<Core.Reply> callback)
        {
            var url = Url + "/api/v1/link" + path;
            var json = body == null ? null : body.ToString(Formatting.None);
            var token = Token;
            var headers = new Dictionary<string, string> { ["Accept"] = "application/json" };
            if (json != null) headers["Content-Type"] = "application/json";

            // The framework does not check the site's certificate, so the token never travels: the key id names the
            // server without revealing it, and the signed answer, bound to the signed nonce, proves who replied.
            var nonce = Core.NewNonce();
            _lastTimestamp = Core.NextTimestamp(_lastTimestamp, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            headers["X-Flute-Key"] = Core.KeyId(token);
            headers["X-Flute-Nonce"] = nonce;
            headers["X-Flute-Timestamp"] = _lastTimestamp.ToString(CultureInfo.InvariantCulture);
            headers["X-Flute-Signature"] = Core.Sign(token, _lastTimestamp, method, Core.RequestTarget(url), Encoding.UTF8.GetBytes(json ?? ""), nonce);

            // NextTick: Oxide already calls back on the main thread, Carbon does not.
            webrequest.Enqueue(url, json, (code, text) => NextTick(() => callback(Core.OpenAnswer(token, nonce, code, text))),
                this, method == "GET" ? RequestMethod.GET : RequestMethod.POST, headers, 15f);
        }

        #endregion

        #region Commands from the site

        private List<string> Actions()
        {
            var actions = new List<string>
            {
                "player.kick", "message.player", "message.broadcast", "notify.player",
                "group.add", "group.remove", "ban.apply", "ban.lift", "comms.gag", "comms.unblock", "menu.refresh", "rust.item.give",
            };
            if (_config.AllowRaw) actions.Add("raw");
            if (_config.Economy.Values.Any(name => EconomyPlugin(name) != null))
            {
                actions.Add("economy.deposit");
                actions.Add("economy.withdraw");
            }

            return actions;
        }

        private void RunDue(long now)
        {
            var due = Core.TakeDue(_store, now);
            if (due.Count == 0) return;

            foreach (var command in due)
            {
                Core.Outcome outcome;
                try
                {
                    outcome = Execute(command, now);
                }
                catch (Exception ex)
                {
                    LogError($"Command #{command.Id} ({command.Action ?? "raw"}) failed: {ex.Message}");
                    outcome = Core.Outcome.Failed("exception");
                }

                Core.Finish(_store, command, outcome, now);
            }

            _dirty = true;
            SyncSoon(2);
        }

        private Core.Outcome Execute(Core.Command command, long now)
        {
            var online = command.PlayerId == null ? null : players.Connected.FirstOrDefault(p => p.Id == command.PlayerId);
            if (command.RequireOnline && online == null) return Core.Outcome.Offline;

            if (command.Kind == "raw") return Raw(command);

            switch (command.Action)
            {
                case "player.kick":
                    if (online == null) return Core.Outcome.Offline;
                    online.Kick(command.Arg("reason") ?? "");
                    return Core.Outcome.Done;

                case "message.player":
                    if (online == null) return Core.Outcome.Offline;
                    if (string.IsNullOrEmpty(command.Arg("text"))) return Core.Outcome.InvalidArgs;
                    online.Message(command.Arg("text"), Phrase("Prefix", online.Id));
                    return Core.Outcome.Done;

                case "message.broadcast":
                    if (string.IsNullOrEmpty(command.Arg("text"))) return Core.Outcome.InvalidArgs;
                    server.Broadcast(command.Arg("text"), Phrase("Prefix", null));
                    return Core.Outcome.Done;

                case "notify.player":
                    return Notify(command, online);

                case "group.add":
                case "group.remove":
                    return Group(command, command.Action == "group.add");

                case "ban.apply":
                    return Ban(command, online, now);

                case "ban.lift":
                    return Unban(command, now);

                case "comms.gag":
                    return Gag(command, now);

                case "comms.unblock":
                    return Ungag(command);

                case "menu.refresh":
                    DropMenus(command.PlayerId);
                    return Core.Outcome.Done;

                case "rust.item.give":
                    return GiveItem(command);

                case "economy.deposit":
                case "economy.withdraw":
                    return Economy(command, command.Action == "economy.deposit");

                default:
                    return Core.Outcome.Unsupported;
            }
        }

        private Core.Outcome Raw(Core.Command command)
        {
            if (!_config.AllowRaw || string.IsNullOrWhiteSpace(command.Text)) return Core.Outcome.Unsupported;

            var rule = Core.FindBlocked(command.Text, _config.Blacklist.Concat(Core.AlwaysBlocked));
            if (rule != null)
            {
                LogWarning($"Command #{command.Id} refused by the blacklist ('{rule}')");
                return Core.Outcome.InvalidArgs;
            }

            server.Command(command.Text);
            return Core.Outcome.Done;
        }

        private Core.Outcome Notify(Core.Command command, IPlayer online)
        {
            if (online == null) return Core.Outcome.Offline;
            var title = command.Arg("title") ?? "";
            var text = command.Arg("text") ?? "";
            if (title.Length == 0 && text.Length == 0) return Core.Outcome.InvalidArgs;
            ShowNotify(online, title, text, command.Arg("icon"));
            return Core.Outcome.Done;
        }

        private void ShowNotify(IPlayer online, string title, string text, string icon)
        {
            // The toast is short-lived and cuts long lines, so the full text also goes to chat.
            var player = FindOnline(online.Id);
            if (player != null)
                player.ShowToast(icon == "error" || icon == "warning" ? GameTip.Styles.Red_Normal : GameTip.Styles.Blue_Long, title.Length > 0 ? title : text);

            online.Message(title.Length > 0 && text.Length > 0 ? $"<color=#8fbf4d>{title}</color> {text}" : title + text, Phrase("Prefix", online.Id));
        }

        private Core.Outcome Group(Core.Command command, bool add)
        {
            var group = command.Arg("group");
            if (command.PlayerId == null || string.IsNullOrEmpty(group)) return Core.Outcome.InvalidArgs;

            var key = Core.GroupKey(command.PlayerId, group);
            if (!add)
            {
                permission.RemoveUserGroup(command.PlayerId, group);
                _store.GroupUntil.Remove(key);
                return Core.Outcome.Done;
            }

            if (!permission.GroupExists(group))
            {
                LogWarning($"Command #{command.Id}: the group '{group}' does not exist — create it with oxide.group add {group}");
                return Core.Outcome.InvalidArgs;
            }

            // Whoever controls the site must not make themselves a server admin: protected names and groups holding admin-level permissions are refused.
            var privileged = Core.PrivilegedGroup(group, _config.ProtectedGroups, permission.GetGroupPermissions(group, true));
            if (privileged != null)
            {
                LogWarning($"Command #{command.Id}: the group '{group}' is not granted by the site ({privileged})");
                return Core.Outcome.InvalidArgs;
            }

            long until = 0;
            if (!string.IsNullOrEmpty(command.Arg("expires_at")) && !Core.TryParseTime(command.Arg("expires_at"), out until))
                return Core.Outcome.InvalidArgs;

            permission.AddUserGroup(command.PlayerId, group);
            // The site removes the group itself when the term ends; the stored date only covers a site that is down then.
            if (until > 0) _store.GroupUntil[key] = until;
            else _store.GroupUntil.Remove(key);
            return Core.Outcome.Done;
        }

        private void ExpireGroups(long now)
        {
            foreach (var key in Core.ExpiredGroups(_store, now))
            {
                var parts = key.Split(new[] { '|' }, 2);
                permission.RemoveUserGroup(parts[0], parts[1]);
                _store.GroupUntil.Remove(key);
                _dirty = true;
            }
        }

        private Core.Outcome Ban(Core.Command command, IPlayer online, long now)
        {
            ulong steamId;
            if (command.PlayerId == null || !ulong.TryParse(command.PlayerId, out steamId)) return Core.Outcome.InvalidArgs;

            // users.cfg is read back as console lines: a newline, quote or ';' in a site text would add a line of its own (ownerid …).
            var reason = Core.CfgText(command.Arg("reason"), 128);
            var duration = Math.Max(0, command.Long("duration"));
            var admin = Core.CfgText(command.Arg("admin"), 64);
            // The native ban list has no "banned by" column: the moderator's name lives in the note.
            var notes = string.IsNullOrEmpty(admin) ? reason : $"{reason} (by {admin})".Trim();

            _echo.Mark(command.PlayerId, "ban", "issued", command.Arg("ref"), now);
            ServerUsers.Set(steamId, ServerUsers.UserGroup.Banned, Core.CfgText(online?.Name ?? command.PlayerName, 64, "unnamed"), notes,
                duration > 0 ? now + duration : -1L);
            ServerUsers.Save();

            if (online != null) online.Kick(Phrase("Banned", online.Id, reason));
            return Core.Outcome.Done;
        }

        private Core.Outcome Unban(Core.Command command, long now)
        {
            ulong steamId;
            if (command.PlayerId == null || !ulong.TryParse(command.PlayerId, out steamId)) return Core.Outcome.InvalidArgs;
            if (ActiveBan(steamId) == null) return Core.Outcome.Done;

            _echo.Mark(command.PlayerId, "ban", "lifted", command.Arg("ref"), now);
            ServerUsers.Remove(steamId);
            ServerUsers.Save();
            return Core.Outcome.Done;
        }

        // Not ServerUsers.Get(): it removes an expired entry as a side effect, which fires the unban hook.
        private static ServerUsers.User ActiveBan(ulong steamId)
        {
            foreach (var user in ServerUsers.GetAll(ServerUsers.UserGroup.Banned))
                if (user.steamid == steamId) return user;
            return null;
        }

        private Core.Outcome Gag(Core.Command command, long now)
        {
            var player = FindOnline(command.PlayerId);
            if (player == null) return Core.Outcome.Offline;

            var duration = Math.Max(0, command.Long("duration"));
            player.State.chatMuted = true;
            player.State.chatMuteExpiryTimestamp = duration > 0 ? now + duration : 0;
            player.SetPlayerFlag(BasePlayer.PlayerFlags.ChatMute, true);
            player.ChatMessage(Phrase("Gagged", player.UserIDString, command.Arg("reason") ?? ""));
            return Core.Outcome.Done;
        }

        private Core.Outcome Ungag(Core.Command command)
        {
            var type = command.Arg("type") ?? "all";
            if (type == "mute") return Core.Outcome.Unsupported;
            if (type != "gag" && type != "all") return Core.Outcome.InvalidArgs;

            var player = FindOnline(command.PlayerId);
            if (player == null) return Core.Outcome.Offline;

            player.State.chatMuted = false;
            player.State.chatMuteExpiryTimestamp = 0;
            player.SetPlayerFlag(BasePlayer.PlayerFlags.ChatMute, false);
            player.ChatMessage(Phrase("Ungagged", player.UserIDString));
            return Core.Outcome.Done;
        }

        private static BasePlayer FindOnline(string playerId)
        {
            ulong steamId;
            if (playerId == null || !ulong.TryParse(playerId, out steamId)) return null;
            var player = BasePlayer.FindByID(steamId);
            return player != null && player.IsConnected ? player : null;
        }

        private Core.Outcome GiveItem(Core.Command command)
        {
            Core.ItemGift gift;
            if (!Core.ParseItemGift(command, out gift)) return Core.Outcome.InvalidArgs;
            var definition = ItemManager.FindItemDefinition(gift.Item);
            if (definition == null) return Core.Outcome.InvalidArgs;

            // A sleeper's inventory can be looted, so a sleeping player counts as away.
            var player = FindOnline(command.PlayerId);
            if (player == null || player.IsSleeping()) return Core.Outcome.Offline;
            if (player.IsDead() || player.IsWounded()) return Core.Outcome.Deferred("player_dead", 30);

            if (gift.Blueprint)
            {
                if (definition.Blueprint == null) return Core.Outcome.InvalidArgs;
                if (!player.blueprints.IsUnlocked(definition)) player.blueprints.Unlock(definition);
                return Core.Outcome.Done;
            }

            var stacks = Core.Stacks(gift.Amount, definition.stackable);
            if (stacks == null) return Core.Outcome.InvalidArgs;

            // ponytail: only empty slots count, half-full stacks of the same item do not — it may ask for
            // room that merging would have found, but it can never hand over half a delivery.
            var main = player.inventory.containerMain;
            var belt = player.inventory.containerBelt;
            var free = main.capacity - main.itemList.Count + belt.capacity - belt.itemList.Count;
            var fits = Core.StacksThatFit(stacks.Count, free);
            if (fits < stacks.Count && !gift.Drop)
            {
                player.ChatMessage(Phrase("Prefix", player.UserIDString) + " " + Phrase("InventoryFull", player.UserIDString, stacks.Count - fits));
                return Core.Outcome.Deferred("inventory_full", 60);
            }

            for (var i = 0; i < stacks.Count; i++)
            {
                var item = ItemManager.Create(definition, stacks[i], gift.Skin);
                if (item == null) continue;
                if (gift.Name != null) item.name = gift.Name;
                // Past this point the delivery always completes: what the inventory refuses lands at the feet.
                if (i < fits && player.inventory.GiveItem(item)) continue;
                item.Drop(player.GetDropPosition(), player.GetDropVelocity());
            }

            return Core.Outcome.Done;
        }

        private Oxide.Core.Plugins.Plugin EconomyPlugin(string name)
        {
            if (name != "Economics" && name != "ServerRewards") return null;
            var plugin = plugins.Find(name);
            return plugin != null && plugin.IsLoaded ? plugin : null;
        }

        private Core.Outcome Economy(Core.Command command, bool deposit)
        {
            string name;
            if (!_config.Economy.TryGetValue((command.Arg("currency") ?? "").ToLowerInvariant(), out name)) return Core.Outcome.Unsupported;
            var plugin = EconomyPlugin(name);
            if (plugin == null) return Core.Outcome.Unsupported;

            var amount = command.Double("amount");
            if (command.PlayerId == null || amount <= 0) return Core.Outcome.InvalidArgs;

            object result;
            if (name == "ServerRewards")
            {
                // Reward points are whole numbers.
                if (amount != Math.Floor(amount) || amount > int.MaxValue) return Core.Outcome.InvalidArgs;
                result = plugin.Call(deposit ? "AddPoints" : "TakePoints", command.PlayerId, (int)amount);
            }
            else
            {
                result = plugin.Call(deposit ? "Deposit" : "Withdraw", command.PlayerId, amount);
            }

            return result is bool && (bool)result ? Core.Outcome.Done : Core.Outcome.Failed("economy_refused");
        }

        #endregion

        #region Game events

        private void AddEvent(string type, string playerId, string name, JObject data)
        {
            _events.Add(Core.Event(type, _eventPrefix + "-" + (++_eventSeq), Now(), playerId, name, data));
        }

        private void OnUserConnected(IPlayer player)
        {
            if (player == null || !Core.IsSteamId(player.Id)) return;
            _joinedAt[player.Id] = Now();
            AddEvent("player.join", player.Id, player.Name, new JObject());
            // Commands that need the player online are only sent once the site has seen them in the list.
            SyncSoon();
        }

        private void OnUserDisconnected(IPlayer player, string reason)
        {
            if (player == null || !Core.IsSteamId(player.Id)) return;
            _cooldown.Remove(player.Id);
            _menus.Remove(player.Id);
            _reports.Remove(player.Id);
            _reportBook.Forget(player.Id);
            CutStats(player.Id);

            var data = new JObject { ["reason"] = reason ?? "" };
            long joined;
            if (_joinedAt.TryGetValue(player.Id, out joined))
            {
                data["seconds"] = Math.Max(0, Now() - joined);
                _joinedAt.Remove(player.Id);
            }

            AddEvent("player.quit", player.Id, player.Name, data);
        }

        private void OnPlayerDeath(BasePlayer victim, HitInfo info)
        {
            if (!_config.Deaths || victim == null || victim.IsNpc || !Core.IsSteamId(victim.UserIDString)) return;

            var weapon = "";
            var data = new JObject();
            if (info != null)
            {
                if (info.Weapon != null) weapon = info.Weapon.ShortPrefabName;
                else if (info.WeaponPrefab != null) weapon = info.WeaponPrefab.ShortPrefabName;

                var killer = info.InitiatorPlayer;
                if (killer != null && killer != victim && !killer.IsNpc && Core.IsSteamId(killer.UserIDString))
                {
                    data["attacker"] = Core.Steam(killer.UserIDString);
                    data["attacker_name"] = killer.displayName;
                }
            }

            data["weapon"] = weapon ?? "";
            data["headshot"] = info != null && info.isHeadshot;
            AddEvent("player.death", victim.UserIDString, victim.displayName, data);
        }

        private void OnUserBanned(string name, string id, string address, string reason, long expiry)
        {
            if (!Core.IsSteamId(id)) return;

            var now = Now();
            string reference;
            var ours = _echo.Take(id, "ban", "issued", now, out reference);
            if (ours && reference == null) return;

            var data = new JObject
            {
                ["reason"] = reason ?? "",
                ["duration"] = Core.BanDuration(expiry, now),
                ["source"] = "rust",
            };
            if (reference != null) data["ref"] = reference;
            AddEvent("ban.issued", id, name, data);
            SyncSoon(2);
        }

        private void OnUserUnbanned(string name, string id, string address)
        {
            ulong steamId;
            if (!Core.IsSteamId(id) || !ulong.TryParse(id, out steamId)) return;

            // The game removes a ban that ran out through the same call; that is not a lift.
            var user = ActiveBan(steamId);
            if (user == null) return;
            var knownName = user.username;

            // Re-banning removes the old entry first: wait a tick to see whether the player is banned again.
            NextTick(() =>
            {
                if (ActiveBan(steamId) != null) return;

                string reference;
                var ours = _echo.Take(id, "ban", "lifted", Now(), out reference);
                if (ours && reference == null) return;

                var data = new JObject { ["source"] = "rust" };
                if (reference != null) data["ref"] = reference;
                AddEvent("ban.lifted", id, knownName, data);
                SyncSoon(2);
            });
        }

        #endregion

        #region Player statistics

        private static readonly string[] StatsHooks =
        {
            nameof(OnEntityDeath), nameof(OnPatrolHelicopterKill), nameof(OnDispenserGathered), nameof(OnDispenserBonusReceived),
            nameof(OnCollectiblePickedup), nameof(OnItemCraftFinished), nameof(OnEntityBuilt), nameof(OnWeaponFired), nameof(OnPlayerAttack),
        };

        private readonly HashSet<ulong> _helisDown = new HashSet<ulong>();

        private void Count(BasePlayer player, string word, long amount = 1)
        {
            if (player == null || player.IsNpc || !Ready || !Core.IsSteamId(player.UserIDString)) return;
            _stats.Add(player.UserIDString, word, amount);
        }

        private void CutStats(string playerId)
        {
            foreach (var ev in _stats.Cut(_eventPrefix, Now(), playerId)) _events.Add(ev);
        }

        // Gen2 scientists share BaseNPC2 with the animals, so they are told apart first.
        private static string CreatureWord(BaseEntity entity)
        {
            if (entity is BasePlayer || entity is Rust.Ai.Gen2.ScientistNPC2 || entity is Zombie) return "npcs";
            return entity is Rust.Ai.Gen2.BaseNPC2 || entity is BaseNpc || entity is SimpleShark ? "animals" : null;
        }

        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            if (entity == null) return;
            var killer = info?.InitiatorPlayer;
            var victim = entity as BasePlayer;
            if (victim != null && !victim.IsNpc)
            {
                // Kills of awake players are already in player.death; only what it cannot say is counted here.
                if (killer == victim || (killer == null && victim.lastDamage == Rust.DamageType.Suicide)) Count(victim, "suicides");
                else if (killer != null && victim.IsSleeping() && Core.IsSteamId(victim.UserIDString)) Count(killer, "sleepers");
                return;
            }

            if (killer == null) return;
            var word = CreatureWord(entity);
            if (word == null && entity is BradleyAPC) word = "apcs";
            if (word == null && entity is LootContainer && entity.ShortPrefabName.Contains("barrel")) word = "barrels";
            if (word != null) Count(killer, word);
        }

        // The game turns a lethal hit into a crash and resets the health, so the kill is taken here, once per helicopter.
        private void OnPatrolHelicopterKill(PatrolHelicopter heli, HitInfo info)
        {
            if (heli?.net == null || !_helisDown.Add(heli.net.ID.Value)) return;
            Count(info?.InitiatorPlayer, "helis");
        }

        private void OnDispenserGathered(ResourceDispenser dispenser, BasePlayer player, Item item) => Count(player, "gathered", item?.amount ?? 0);

        private void OnDispenserBonusReceived(ResourceDispenser dispenser, BasePlayer player, Item item) => Count(player, "gathered", item?.amount ?? 0);

        private void OnCollectiblePickedup(CollectibleEntity collectible, BasePlayer player, Item item) => Count(player, "gathered", item?.amount ?? 0);

        private void OnItemCraftFinished(ItemCraftTask task, Item item, ItemCrafter crafter) => Count(crafter?.owner, "crafted", item?.amount ?? 0);

        private void OnEntityBuilt(Planner planner, UnityEngine.GameObject go) => Count(planner?.GetOwnerPlayer(), "built");

        // Shots and hits are both counted per projectile, so a shotgun's pellets keep the ratio honest.
        private void OnWeaponFired(BaseProjectile weapon, BasePlayer player, ItemModProjectile mod, ProtoBuf.ProjectileShoot shot)
            => Count(player, "shots", shot?.projectiles?.Count ?? 0);

        private void OnPlayerAttack(BasePlayer attacker, HitInfo info)
        {
            if (info != null && info.IsProjectile() && info.HitEntity != attacker && CreatureWord(info.HitEntity) != null) Count(attacker, "hits");
        }

        #endregion

        #region Player and admin commands

        private bool CanAsk(IPlayer player)
        {
            if (player.IsServer || !Core.IsSteamId(player.Id)) return false;
            if (!Ready)
            {
                Tell(player, "NotConfigured");
                return false;
            }

            // The site allows 5 link attempts a minute per player; this keeps chat spam away from it.
            var now = Now();
            long last;
            if (_cooldown.TryGetValue(player.Id, out last) && now - last < 3)
            {
                Tell(player, "Cooldown");
                return false;
            }

            _cooldown[player.Id] = now;
            return true;
        }

        private void TellError(IPlayer player, Core.Reply reply)
        {
            switch (reply.Error)
            {
                case "link_code_invalid": Tell(player, "LinkInvalid"); break;
                case "already_linked": Tell(player, "LinkTaken"); break;
                case "not_linked": Tell(player, "NotLinked", _config.LinkCommand); break;
                case "too_many_requests": Tell(player, "Cooldown"); break;
                case "feature_disabled": Tell(player, "MenuDisabled"); break;
                default:
                    Tell(player, "SiteError");
                    LogWarning($"Request for {player.Id} failed: {reply.Error ?? "http_" + reply.Code}");
                    break;
            }
        }

        private void CmdLink(IPlayer player, string command, string[] args)
        {
            if (args.Length == 0 || args[0].Trim().Length == 0)
            {
                Tell(player, "LinkUsage", _config.LinkCommand);
                return;
            }

            if (!CanAsk(player)) return;

            var body = new JObject { ["identity"] = Core.Steam(player.Id), ["name"] = player.Name, ["code"] = args[0].Trim() };
            Request("POST", "/accounts/link", body, reply =>
            {
                if (!player.IsConnected) return;
                if (!reply.Ok)
                {
                    TellError(player, reply);
                    return;
                }

                // Until the owner confirms on the site nothing is linked: show the site's own words.
                var message = reply.Data.Value<string>("message");
                if (reply.Data.Value<bool?>("pending") != true && reply.Data.Value<bool?>("linked") == true)
                    Tell(player, "LinkAlready", reply.Data.Value<string>("name") ?? "");
                else if (!string.IsNullOrEmpty(message))
                    player.Message(message, Phrase("Prefix", player.Id));
            });
        }

        private void CmdLogin(IPlayer player, string command, string[] args)
        {
            if (!CanAsk(player)) return;

            Request("POST", "/accounts/login-url", new JObject { ["identity"] = Core.Steam(player.Id) }, reply =>
            {
                if (!player.IsConnected) return;
                var url = reply.Ok ? reply.Data.Value<string>("url") : null;
                if (string.IsNullOrEmpty(url))
                {
                    TellError(player, reply);
                    return;
                }

                long expires;
                var minutes = Core.TryParseTime(reply.Data.Value<string>("expires_at"), out expires) ? Math.Max(1, (expires - Now()) / 60) : 10;
                Tell(player, "LoginUrl", url, minutes);
            });
        }

        private void CmdBalance(IPlayer player, string command, string[] args)
        {
            if (!CanAsk(player)) return;

            Request("GET", "/players/steam:" + player.Id, null, reply =>
            {
                if (!player.IsConnected) return;
                if (!reply.Ok)
                {
                    TellError(player, reply);
                    return;
                }

                if (reply.Data.Value<bool?>("linked") != true)
                {
                    Tell(player, "NotLinked", _config.LinkCommand);
                    return;
                }

                var balance = reply.Data["balance"];
                var amount = balance == null || balance.Type == JTokenType.Null ? "0" : Convert.ToString(((JValue)balance).Value, CultureInfo.InvariantCulture);
                Tell(player, "Balance", (amount + " " + reply.Data.Value<string>("currency")).Trim());
            });
        }

        [Command("flute.setup")]
        private void CmdSetup(IPlayer caller, string command, string[] args)
        {
            // Console only: an in-game admin could point the plugin at a site of their own and collect the token.
            if (!caller.IsServer)
            {
                caller.Reply("flute.setup runs only in the server console.");
                return;
            }

            if (_envToken != null)
            {
                caller.Reply("FLUTE_SERVER_TOKEN is set: the site URL and token come only from FLUTE_SITE_URL and FLUTE_SERVER_TOKEN.");
                return;
            }

            if (args.Length < 2)
            {
                caller.Reply("Usage: flute.setup <site url> <server token>");
                return;
            }

            var url = args[0].Trim().TrimEnd('/');
            var token = args[1].Trim();
            var urlProblem = Core.CheckUrl(url, _config.AllowInsecureHttp);
            if (urlProblem != null)
            {
                caller.Reply(urlProblem);
                return;
            }

            if (!token.StartsWith("flute_srv_", StringComparison.Ordinal))
            {
                caller.Reply("The token must start with flute_srv_ — copy it from Admin → Servers → server → GameLink");
                return;
            }

            _config.Url = url;
            _config.Token = token;
            SaveConfig();

            _failures = 0;
            _nextSyncAt = 0;
            _setupCaller = caller;
            caller.Reply($"Saved. Connecting to {url}…");
        }

        [Command("flute.status")]
        private void CmdStatus(IPlayer caller, string command, string[] args)
        {
            if (!caller.IsServer && !caller.IsAdmin)
            {
                Tell(caller, "NoPermission");
                return;
            }

            // Only the public prefix of the token is ever shown.
            var site = Ready
                ? $"{Url} (token {Token.Substring(0, Math.Min(16, Token.Length))}…{(_envToken != null ? " from FLUTE_SERVER_TOKEN" : "")})"
                : "not configured — flute.setup <url> <token>";
            caller.Reply($"FluteRustConnect {PluginVersion}\nSite: {site}\n"
                + $"Last sync: {(_lastSyncOk > 0 ? (Now() - _lastSyncOk) + " s ago, server #" + _serverId : "never")}\n"
                + $"Last error: {_lastError ?? "none"}\n"
                + $"Queue: {_store.Queue.Count} waiting, {_store.Acks.Count} acks unsent, {_events.Count} events buffered ({_events.Dropped} dropped)\n"
                + $"Actions: {string.Join(", ", Actions())}");
        }

        #endregion

        #region In-game menu

        private const string MenuUi = "FluteRustConnect.Menu";
        private const int MenuWidth = 480;

        private class MenuState
        {
            public JObject Root;
            public readonly List<string> Path = new List<string>();
            public int Page;
            public bool Open;
            public bool Busy;
            public string ConfirmItem;
            public JObject ConfirmPayload;
            public string ConfirmText;
            public string Url;

            public bool InDialog => Url != null || ConfirmItem != null;

            public void ClearDialog()
            {
                Url = null;
                ConfirmItem = null;
                ConfirmPayload = null;
                ConfirmText = null;
            }
        }

        private readonly Dictionary<string, MenuState> _menus = new Dictionary<string, MenuState>();
        private bool _menuEnabled = true;
        private string _menuVersion;

        private void Say(IPlayer player, string text) => player.Message(text, Phrase("Prefix", player.Id));

        // An answer may arrive after the player closed the menu or reconnected: then it must not draw anything.
        private bool Live(IPlayer player, MenuState state)
        {
            MenuState current;
            return player.IsConnected && state.Open && _menus.TryGetValue(player.Id, out current) && current == state;
        }

        private void CmdMenu(IPlayer player, string command, string[] args) => OpenMenu(player, null);

        private void CmdSettings(IPlayer player, string command, string[] args) => OpenMenu(player, "core.settings");

        private void OpenMenu(IPlayer player, string startPage)
        {
            if (player.IsServer || !Core.IsSteamId(player.Id)) return;
            if (!Ready)
            {
                Tell(player, "NotConfigured");
                return;
            }

            if (!_menuEnabled)
            {
                Tell(player, "MenuDisabled");
                return;
            }

            CloseReport(player.Id);
            MenuState state;
            if (!_menus.TryGetValue(player.Id, out state)) _menus[player.Id] = state = new MenuState();
            state.Path.Clear();
            if (startPage != null) state.Path.Add(startPage);
            state.Page = 0;
            state.Busy = false;
            state.ClearDialog();
            state.Open = true;
            DrawMenu(player, state);
        }

        [Command("flute.ui")]
        private void CmdUi(IPlayer player, string command, string[] args)
        {
            MenuState state;
            if (args.Length == 0 || !_menus.TryGetValue(player.Id, out state) || !state.Open) return;
            if (args[0] == "close")
            {
                CloseMenu(player.Id, state);
                return;
            }

            // One request at a time per player: a double click must not buy twice.
            if (state.Busy) return;

            switch (args[0])
            {
                case "back":
                    if (state.InDialog) state.ClearDialog();
                    else if (state.Path.Count > 0) state.Path.RemoveAt(state.Path.Count - 1);
                    else
                    {
                        CloseMenu(player.Id, state);
                        return;
                    }

                    state.Page = 0;
                    DrawMenu(player, state);
                    break;

                case "page":
                    int page;
                    if (state.InDialog || args.Length < 2 || !int.TryParse(args[1], out page)) return;
                    state.Page = page;
                    DrawMenu(player, state);
                    break;

                case "open":
                    if (!state.InDialog && args.Length > 1) MenuSelect(player, state, args[1]);
                    break;

                case "yes":
                    if (state.ConfirmItem == null) return;
                    var item = state.ConfirmItem;
                    var payload = new JObject(state.ConfirmPayload) { ["confirmed"] = true };
                    state.ClearDialog();
                    PostMenuAction(player, state, item, payload);
                    break;
            }
        }

        private void MenuSelect(IPlayer player, MenuState state, string id)
        {
            if (state.Root == null)
            {
                FetchMenu(player, state);
                return;
            }

            // Only what the player can see on the open page is accepted, whatever the console command says.
            var row = Core.MenuRowsOf(Core.MenuPage(state.Root, state.Path)).FirstOrDefault(r => r.Id == id);
            if (row == null || !row.Selectable) return;

            switch (row.Type)
            {
                case "page":
                    state.Path.Add(id);
                    state.Page = 0;
                    DrawMenu(player, state);
                    break;
                case "button":
                    PostMenuAction(player, state, id, new JObject());
                    break;
                case "toggle":
                    PostMenuAction(player, state, id, new JObject { ["value"] = !row.Value });
                    break;
            }
        }

        private void FetchMenu(IPlayer player, MenuState state)
        {
            if (state.Busy) return;
            state.Busy = true;

            var locale = Uri.EscapeDataString(lang.GetLanguage(player.Id) ?? "en");
            Request("GET", "/menu?identity=steam:" + player.Id + "&locale=" + locale, null, reply =>
            {
                state.Busy = false;
                if (!Live(player, state)) return;

                var root = reply.Ok ? reply.Data["root"] as JObject : null;
                if (root == null || reply.Data.Value<bool?>("enabled") == false)
                {
                    CloseMenu(player.Id, state);
                    if (!reply.Ok) TellError(player, reply);
                    else Tell(player, reply.Data.Value<bool?>("enabled") == false ? "MenuDisabled" : "MenuEmpty");
                    return;
                }

                state.Root = root;
                DrawMenu(player, state);
            });
        }

        private void PostMenuAction(IPlayer player, MenuState state, string itemId, JObject payload)
        {
            state.Busy = true;

            // A new id for every click: the site answers a repeated id with the first result instead of charging again.
            var body = new JObject
            {
                ["identity"] = Core.Steam(player.Id),
                ["item_id"] = itemId,
                ["payload"] = new JObject(payload) { ["request_id"] = Guid.NewGuid().ToString("N") },
            };

            Request("POST", "/menu/action", body, reply =>
            {
                state.Busy = false;
                if (!Live(player, state)) return;

                if (!reply.Ok)
                {
                    if (reply.Error == "unknown_menu_item")
                    {
                        // The menu changed under the player: show the new one.
                        state.Root = null;
                        DrawMenu(player, state);
                        return;
                    }

                    if (reply.Error == "menu_item_disabled" && !string.IsNullOrEmpty(reply.Message)) Say(player, reply.Message);
                    else TellError(player, reply);
                    if (reply.Error == "feature_disabled") CloseMenu(player.Id, state);
                    return;
                }

                var data = reply.Data;
                var result = data.Value<string>("result");
                var message = data.Value<string>("message");
                if (result == "confirm")
                {
                    var confirm = data["confirm"] as JObject;
                    state.ConfirmItem = itemId;
                    state.ConfirmPayload = payload;
                    state.ConfirmText = (confirm == null ? null : confirm.Value<string>("text")) ?? message ?? "?";
                    DrawMenu(player, state);
                    return;
                }

                if (!string.IsNullOrEmpty(message)) Say(player, message);

                var notify = data["notify"] as JObject;
                if (notify != null) ShowNotify(player, notify.Value<string>("title") ?? "", notify.Value<string>("text") ?? "", notify.Value<string>("icon"));

                var open = data["open_url"] as JObject;
                var url = open == null ? null : open.Value<string>("url");
                if (!string.IsNullOrEmpty(url))
                {
                    // The game cannot open a browser; chat and the F1 console are where players copy links from.
                    state.Url = url;
                    var target = FindOnline(player.Id);
                    if (target != null) target.ConsoleMessage(url);
                    Tell(player, "LinkSent", url);
                }

                // What was bought arrives as commands in the next sync.
                if (result == "ok") SyncSoon();
                if (data.Value<bool?>("refresh") == true) state.Root = null;
                DrawMenu(player, state);
            });
        }

        private void DropMenus(string playerId)
        {
            foreach (var pair in _menus)
                if (playerId == null || pair.Key == playerId) pair.Value.Root = null;
        }

        private void CloseMenu(string playerId, MenuState state)
        {
            state.Open = false;
            state.ClearDialog();
            var target = FindOnline(playerId);
            if (target != null) CuiHelper.DestroyUi(target, MenuUi);
        }

        private void CloseAllMenus()
        {
            foreach (var pair in _menus)
                if (pair.Value.Open) CloseMenu(pair.Key, pair.Value);
            foreach (var playerId in _reports.Keys.ToList()) CloseReport(playerId);
        }

        private void DrawMenu(IPlayer player, MenuState state)
        {
            var target = FindOnline(player.Id);
            if (target == null) return;

            if (!state.InDialog && state.Root == null)
            {
                FetchMenu(player, state);
                return;
            }

            var id = player.Id;
            var ui = UiWindow(id, "flute.ui close");

            if (state.ConfirmItem != null)
            {
                UiLabel(ui, state.ConfirmText, 60, 200, 14, UnityEngine.TextAnchor.MiddleCenter, "0.92 0.92 0.92 1");
                UiButton(ui, Phrase("MenuYes", id), "flute.ui yes", 290, 34, 100, MenuWidth / 2 + 6);
                UiButton(ui, Phrase("MenuNo", id), "flute.ui back", 290, 34, MenuWidth / 2 + 6, 100);
            }
            else if (state.Url != null)
            {
                UiLabel(ui, Phrase("MenuLink", id), 70, 60, 13, UnityEngine.TextAnchor.MiddleLeft, "0.75 0.75 0.75 1");
                var back = new CuiPanel { Image = { Color = "0.16 0.16 0.16 1" } };
                Place(back.RectTransform, 140, 30, 14, 14);
                ui.Add(back, MenuUi);

                var field = new CuiElement { Name = CuiHelper.GetGuid(), Parent = MenuUi };
                field.Components.Add(new CuiInputFieldComponent
                {
                    Text = state.Url, ReadOnly = true, NeedsKeyboard = true, CharsLimit = 1000, FontSize = 12,
                    Align = UnityEngine.TextAnchor.MiddleLeft, Color = "0.92 0.92 0.92 1",
                });
                var rect = new CuiRectTransformComponent();
                Place(rect, 140, 30, 22, 22);
                field.Components.Add(rect);
                ui.Add(field);
                UiButton(ui, Phrase("MenuBack", id), "flute.ui back", 388, 30, 14, MenuWidth - 114);
            }
            else
            {
                DrawPage(ui, state, id);
            }

            CuiHelper.DestroyUi(target, MenuUi);
            CuiHelper.AddUi(target, ui);
        }

        private void DrawPage(CuiElementContainer ui, MenuState state, string id)
        {
            var page = Core.MenuPage(state.Root, state.Path);
            UiLabel(ui, page.Value<string>("label") ?? "", 10, 26, 16, UnityEngine.TextAnchor.MiddleLeft, "1 1 1 1", 14, 110);

            var top = 46;
            var description = page.Value<string>("description");
            if (!string.IsNullOrEmpty(description))
            {
                UiLabel(ui, description, top, 34, 12, UnityEngine.TextAnchor.UpperLeft, "0.65 0.65 0.65 1");
                top += 38;
            }

            int pages;
            foreach (var row in Core.MenuSlice(Core.MenuRowsOf(page), ref state.Page, out pages))
            {
                var text = row.Label;
                if (row.Type == "page") text += "  ›";
                else if (row.Type == "toggle") text += ": " + Phrase(row.Value ? "MenuOn" : "MenuOff", id);
                else if (!string.IsNullOrEmpty(row.Price)) text += "  —  " + row.Price;
                if (row.Disabled && !string.IsNullOrEmpty(row.Reason)) text += " (" + row.Reason + ")";

                if (row.Selectable) UiButton(ui, "  " + text, "flute.ui open " + row.Id, top, 30, 14, 14, UnityEngine.TextAnchor.MiddleLeft);
                else UiLabel(ui, text, top, 30, 13, UnityEngine.TextAnchor.MiddleLeft, row.Disabled ? "0.5 0.5 0.5 1" : "0.8 0.8 0.8 1", 22, 14);
                top += 34;
            }

            if (state.Path.Count > 0) UiButton(ui, Phrase("MenuBack", id), "flute.ui back", 388, 30, 14, MenuWidth - 114);
            UiPager(ui, state.Page, pages, "flute.ui page ");
        }

        // The site menu and the report window share one element, so only one of them is ever on screen.
        private CuiElementContainer UiWindow(string playerId, string closeCommand)
        {
            var ui = new CuiElementContainer();
            var window = new CuiPanel { Image = { Color = "0.09 0.09 0.09 0.97" }, CursorEnabled = true };
            window.RectTransform.AnchorMin = "0.5 0.5";
            window.RectTransform.AnchorMax = "0.5 0.5";
            window.RectTransform.OffsetMin = "-240 -215";
            window.RectTransform.OffsetMax = "240 215";
            ui.Add(window, "Overlay", MenuUi);
            UiButton(ui, Phrase("MenuClose", playerId), closeCommand, 10, 26, MenuWidth - 104, 14);
            return ui;
        }

        private static void UiPager(CuiElementContainer ui, int page, int pages, string command)
        {
            if (pages <= 1) return;
            if (page > 0) UiButton(ui, "‹", command + (page - 1), 388, 30, 180, 262);
            UiLabel(ui, (page + 1) + "/" + pages, 388, 30, 13, UnityEngine.TextAnchor.MiddleCenter, "0.8 0.8 0.8 1", 218, 218);
            if (page < pages - 1) UiButton(ui, "›", command + (page + 1), 388, 30, 262, 180);
        }

        // Positions are pixels from the window's top-left corner.
        private static void Place(CuiRectTransformComponent rect, int top, int height, int left, int right)
        {
            rect.AnchorMin = "0 1";
            rect.AnchorMax = "1 1";
            rect.OffsetMin = left + " " + (-(top + height));
            rect.OffsetMax = (-right) + " " + (-top);
        }

        private static void UiLabel(CuiElementContainer ui, string text, int top, int height, int size, UnityEngine.TextAnchor align, string color, int left = 14, int right = 14)
        {
            var label = new CuiLabel { Text = { Text = text, FontSize = size, Align = align, Color = color } };
            Place(label.RectTransform, top, height, left, right);
            ui.Add(label, MenuUi);
        }

        private static void UiButton(CuiElementContainer ui, string text, string command, int top, int height, int left, int right,
            UnityEngine.TextAnchor align = UnityEngine.TextAnchor.MiddleCenter)
        {
            var button = new CuiButton
            {
                Button = { Command = command, Color = "0.22 0.22 0.22 1" },
                Text = { Text = text, FontSize = 13, Align = align, Color = "0.92 0.92 0.92 1" },
            };
            Place(button.RectTransform, top, height, left, right);
            ui.Add(button, MenuUi);
        }

        #endregion

        #region Player reports

        private class ReportState
        {
            public List<Core.MenuRow> Players;
            public string Target;
            public string TargetName;
            public int Page;
        }

        private readonly Dictionary<string, ReportState> _reports = new Dictionary<string, ReportState>();

        private void OnPlayerChat(BasePlayer player, string message, ConVar.Chat.ChatChannel channel)
        {
            if (player == null || player.IsNpc || !Core.IsSteamId(player.UserIDString)) return;
            _reportBook.Chat(player.UserIDString, message, channel == ConVar.Chat.ChatChannel.Team, Now());
        }

        private void CmdReport(IPlayer player, string command, string[] args)
        {
            if (player.IsServer || !Core.IsSteamId(player.Id)) return;
            if (!Ready)
            {
                Tell(player, "NotConfigured");
                return;
            }

            var others = players.Connected.Where(p => p.Id != player.Id && Core.IsSteamId(p.Id)).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var query = string.Join(" ", args).Trim();
            if (query.Length > 0)
            {
                others = others.Where(p => p.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (others.Count == 0)
                {
                    Tell(player, "ReportNoMatch", Escape(query));
                    return;
                }
            }
            else if (others.Count == 0)
            {
                Tell(player, "ReportNobody");
                return;
            }

            MenuState menu;
            if (_menus.TryGetValue(player.Id, out menu) && menu.Open)
            {
                menu.Open = false;
                menu.ClearDialog();
            }

            var state = new ReportState { Players = others.Select(p => new Core.MenuRow { Id = p.Id, Type = "button", Label = p.Name }).ToList() };
            _reports[player.Id] = state;
            if (query.Length > 0 && others.Count == 1) PickTarget(player, state, others[0].Id);
            else DrawReport(player, state);
        }

        [Command("flute.report")]
        private void CmdReportUi(IPlayer player, string command, string[] args)
        {
            ReportState state;
            if (args.Length == 0 || !_reports.TryGetValue(player.Id, out state)) return;

            int page;
            switch (args[0])
            {
                case "close":
                    CloseReport(player.Id);
                    break;
                case "back":
                    if (state.Target == null)
                    {
                        CloseReport(player.Id);
                        return;
                    }

                    state.Target = null;
                    state.Page = 0;
                    DrawReport(player, state);
                    break;
                case "page":
                    if (args.Length < 2 || !int.TryParse(args[1], out page)) return;
                    state.Page = page;
                    DrawReport(player, state);
                    break;
                case "pick":
                    // Only a player from the list the reporter was shown, whatever the console command says.
                    if (state.Target == null && args.Length > 1 && state.Players.Any(p => p.Id == args[1])) PickTarget(player, state, args[1]);
                    break;
                case "reason":
                    if (state.Target != null && args.Length > 1 && _config.ReportReasons.ContainsKey(args[1])) SubmitReport(player, state, args[1]);
                    break;
            }
        }

        // Limits are checked before the reasons are shown, so nobody picks a reason only to be refused.
        private void PickTarget(IPlayer player, ReportState state, string targetId)
        {
            var target = FindOnline(targetId);
            if (target == null)
            {
                CloseReport(player.Id);
                Tell(player, "ReportGone");
                return;
            }

            if (Limited(player, targetId)) return;
            state.Target = targetId;
            state.TargetName = target.displayName;
            state.Page = 0;
            DrawReport(player, state);
        }

        private void SubmitReport(IPlayer player, ReportState state, string reason)
        {
            var target = FindOnline(state.Target);
            if (target == null)
            {
                CloseReport(player.Id);
                Tell(player, "ReportGone");
                return;
            }

            if (Limited(player, state.Target)) return;
            var now = Now();
            _reportBook.Sent(player.Id, state.Target, now);
            AddEvent("chat.report", player.Id, player.Name, _reportBook.Report(state.Target, target.displayName, reason, ConVar.Server.level, now));
            SyncSoon();
            CloseReport(player.Id);
            Tell(player, "ReportSent", Escape(target.displayName));
        }

        private bool Limited(IPlayer player, string targetId)
        {
            bool sameTarget;
            var wait = _reportBook.Wait(player.Id, targetId, Now(), out sameTarget);
            if (wait == 0) return false;
            CloseReport(player.Id);
            Tell(player, sameTarget ? "ReportSame" : "ReportMany", (wait + 59) / 60);
            return true;
        }

        private string ReasonLabel(string code, string playerId)
        {
            Dictionary<string, string> labels;
            string label;
            if (!_config.ReportReasons.TryGetValue(code, out labels) || labels == null) return code;
            var language = lang.GetLanguage(playerId) ?? "en";
            return labels.TryGetValue(language, out label) && !string.IsNullOrEmpty(label) ? label
                : labels.TryGetValue("en", out label) && !string.IsNullOrEmpty(label) ? label : code;
        }

        private void DrawReport(IPlayer player, ReportState state)
        {
            var target = FindOnline(player.Id);
            if (target == null) return;

            var id = player.Id;
            var ui = UiWindow(id, "flute.report close");
            List<Core.MenuRow> rows;
            string title, command;
            if (state.Target == null)
            {
                title = Phrase("ReportWho", id);
                rows = state.Players;
                command = "flute.report pick ";
            }
            else
            {
                title = Phrase("ReportWhy", id, Escape(state.TargetName));
                rows = _config.ReportReasons.Keys.Select(code => new Core.MenuRow { Id = code, Type = "button", Label = ReasonLabel(code, id) }).ToList();
                command = "flute.report reason ";
                UiButton(ui, Phrase("MenuBack", id), "flute.report back", 388, 30, 14, MenuWidth - 114);
            }

            UiLabel(ui, title, 10, 26, 16, UnityEngine.TextAnchor.MiddleLeft, "1 1 1 1", 14, 110);
            var top = 46;
            int pages;
            foreach (var row in Core.MenuSlice(rows, ref state.Page, out pages))
            {
                UiButton(ui, "  " + Escape(row.Label), command + row.Id, top, 30, 14, 14, UnityEngine.TextAnchor.MiddleLeft);
                top += 34;
            }

            UiPager(ui, state.Page, pages, "flute.report page ");
            CuiHelper.DestroyUi(target, MenuUi);
            CuiHelper.AddUi(target, ui);
        }

        // Player names are shown as they are, not as markup.
        private static string Escape(string text) => UnityEngine.StringEx.EscapeRichText(text ?? "");

        private void CloseReport(string playerId)
        {
            if (!_reports.Remove(playerId)) return;
            var target = FindOnline(playerId);
            if (target != null) CuiHelper.DestroyUi(target, MenuUi);
        }

        #endregion

        #region Core (protocol logic without game or framework types)

        // <core>
        public static class Core
        {
            public const int BatchSize = 100;
            public const int MenuRows = 8;
            public const long DedupeSeconds = 24 * 3600;
            private const int MaxAcks = 5000;

            public class Ack
            {
                [JsonProperty("id")] public long Id;
                [JsonProperty("claim_token")] public string ClaimToken;
                [JsonProperty("status")] public string Status;
                [JsonProperty("reason", NullValueHandling = NullValueHandling.Ignore)] public string Reason;
                [JsonProperty("retry_in", NullValueHandling = NullValueHandling.Ignore)] public int? RetryIn;
            }

            public class Command
            {
                public long Id;
                public string ClaimToken;
                public string Kind;
                public string Text;
                public string Action;
                public JObject Args = new JObject();
                public string PlayerId;
                public string PlayerName;
                public bool RequireOnline;
                public long Delay;
                public long ExpiresAt;
                public long ReceivedAt;

                public string Arg(string key)
                {
                    var token = Args[key];
                    if (token == null || token.Type == JTokenType.Null || token is JContainer) return null;
                    // Json.NET may have turned an ISO string into a local date; give the same moment back as ISO.
                    if (token.Type == JTokenType.Date) return token.Value<DateTime>().ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
                    return Convert.ToString(((JValue)token).Value, CultureInfo.InvariantCulture);
                }

                public long Long(string key)
                {
                    long value;
                    return long.TryParse(Arg(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : 0;
                }

                public double Double(string key)
                {
                    double value;
                    return double.TryParse(Arg(key), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : 0;
                }
            }

            public class Store
            {
                public Dictionary<long, long> Done = new Dictionary<long, long>();
                public List<Ack> Acks = new List<Ack>();
                public List<Command> Queue = new List<Command>();
                public Dictionary<string, long> GroupUntil = new Dictionary<string, long>();
                public List<JObject> Events = new List<JObject>();
            }

            public struct Outcome
            {
                public string Status;
                public string Reason;
                public int? RetryIn;

                public static readonly Outcome Done = new Outcome { Status = "done" };
                public static readonly Outcome Offline = new Outcome { Status = "deferred", Reason = "player_offline", RetryIn = 60 };
                public static readonly Outcome Unsupported = Failed("unsupported_action");
                public static readonly Outcome InvalidArgs = Failed("invalid_args");
                public static Outcome Failed(string reason) => new Outcome { Status = "failed", Reason = reason };
                public static Outcome Deferred(string reason, int retryIn) => new Outcome { Status = "deferred", Reason = reason, RetryIn = retryIn };
            }

            public class Reply
            {
                public int Code;
                public JObject Data;
                public string Error;
                public string Message;
                public bool Ok => Code >= 200 && Code < 300 && Data != null;
            }

            // --- identities and time

            public static bool IsSteamId(string id)
            {
                ulong value;
                return id != null && id.Length == 17 && ulong.TryParse(id, out value) && value > 76561197960265728UL;
            }

            public static JObject Steam(string id) => new JObject { ["type"] = "steam", ["value"] = id };

            public static bool TryParseTime(string iso, out long unix)
            {
                unix = 0;
                DateTimeOffset parsed;
                if (string.IsNullOrEmpty(iso) || !DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out parsed))
                    return false;
                unix = parsed.ToUnixTimeSeconds();
                return true;
            }

            /// Native ban expiry (unix seconds, -1 or 0 = never) → protocol duration (seconds, 0 = permanent).
            public static long BanDuration(long expiry, long now) => expiry <= 0 ? 0 : Math.Max(1, expiry - now);

            // --- request signature

            public static string Sign(string token, long timestampMs, string method, string target, byte[] body, string nonce)
                => Mac(token, timestampMs.ToString(CultureInfo.InvariantCulture) + "\n" + method.ToUpperInvariant() + "\n" + target + "\n" + Sha(body) + "\n" + nonce);

            public static string AnswerSignature(string token, string nonce, int status, string signed)
                => Mac(token, "response\n" + nonce + "\n" + status.ToString(CultureInfo.InvariantCulture) + "\n" + Sha(Encoding.UTF8.GetBytes(signed)));

            private static string Sha(byte[] bytes)
            {
                using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(bytes));
            }

            private static string Mac(string token, string message)
            {
                using (var hmac = new HMACSHA256(Encoding.ASCII.GetBytes(Sha(Encoding.UTF8.GetBytes(token)))))
                    return "sha256=" + Hex(hmac.ComputeHash(Encoding.UTF8.GetBytes(message)));
            }

            /// Names the server in a request: the first 32 hex of sha256(K), one-way, so neither K nor the token can be read from it.
            public static string KeyId(string token) => Sha(Encoding.ASCII.GetBytes(Sha(Encoding.UTF8.GetBytes(token)))).Substring(0, 32);

            /// null when the plugin may talk to this URL, else why not. Plain http shows the whole conversation to anyone on the way.
            public static string CheckUrl(string url, bool allowHttp)
            {
                Uri uri;
                if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
                    return "The URL must start with https://";
                if (uri.Scheme == "http" && !allowHttp)
                    return "http:// is refused: use https://, or set \"Allow an http:// site URL\" to true in the config if the site is on this machine";
                return null;
            }

            /// Text safe inside a quoted value of a console line or cfg file: no control characters, quotes or ';', cut to max.
            public static string CfgText(string text, int max, string fallback = "")
            {
                var sb = new StringBuilder();
                foreach (var c in text ?? "")
                {
                    if (c < 0x20 || c == 0x7F || c == '"' || c == ';' || c == '\\') sb.Append(' ');
                    else sb.Append(c);
                }

                var clean = string.Join(" ", sb.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
                if (clean.Length > max) clean = clean.Substring(0, max).TrimEnd();
                return clean.Length > 0 ? clean : fallback;
            }

            public static string NewNonce()
            {
                var bytes = new byte[16];
                using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
                return Hex(bytes);
            }

            /// Compares without stopping at the first difference, so timing tells nothing about the right value.
            public static bool FixedEquals(string a, string b)
            {
                if (a == null || b == null || a.Length != b.Length) return false;
                var diff = 0;
                for (var i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
                return diff == 0;
            }

            /// Checks the site's signature over an answer and only then reads it. Anything unsigned or wrongly
            /// signed comes back as a network failure (Code 0) with nothing of its content; a plain 401 is the one
            /// answer the site cannot sign, and only its status is believed.
            public static Reply OpenAnswer(string token, string nonce, int code, string text)
            {
                if (code == 0) return new Reply();

                string signed = null, signature = null;
                try
                {
                    var outer = string.IsNullOrEmpty(text) ? null : ParseJson(text);
                    if (outer != null && outer["signed"] != null && outer["signed"].Type == JTokenType.String) signed = (string)outer["signed"];
                    if (outer != null && outer["signature"] != null && outer["signature"].Type == JTokenType.String) signature = (string)outer["signature"];
                }
                catch (JsonException)
                {
                }

                if (signed == null || signature == null)
                {
                    if (code == 401) return new Reply { Code = 401, Error = "unauthorized" };
                    return new Reply { Error = code >= 500 ? "http_" + code : "unsigned_answer" };
                }

                if (!FixedEquals(signature, AnswerSignature(token, nonce, code, signed)))
                    return new Reply { Error = "bad_answer_signature" };

                return ParseReply(code, signed);
            }

            /// The site accepts a timestamp once: never repeat or go back, even when the clock does.
            public static long NextTimestamp(long last, long nowMs) => nowMs > last ? nowMs : last + 1;

            /// The request line target the site signs against: path with a sub-directory prefix, plus the query.
            public static string RequestTarget(string url) => new Uri(url).PathAndQuery;

            private static string Hex(byte[] bytes)
            {
                var sb = new StringBuilder(bytes.Length * 2);
                foreach (var b in bytes) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }

            // --- responses

            public static Reply ParseReply(int code, string text)
            {
                var reply = new Reply { Code = code };
                if (string.IsNullOrEmpty(text)) return reply;
                try
                {
                    var envelope = ParseJson(text);
                    reply.Data = envelope["data"] as JObject;
                    var error = (envelope["errors"] as JArray)?.OfType<JObject>().FirstOrDefault();
                    if (error != null)
                    {
                        reply.Error = error.Value<string>("code");
                        reply.Message = error.Value<string>("message");
                    }
                }
                catch (JsonException)
                {
                    reply.Message = "not a JSON answer";
                }

                return reply;
            }

            /// Dates stay strings: the default would re-read them in the server's time zone.
            public static JObject ParseJson(string text) =>
                JsonConvert.DeserializeObject<JObject>(text, new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });

            /// Seconds to wait after the n-th failure in a row: half the window fixed, half random.
            public static double Backoff(int failures, double max, double random01)
            {
                var window = Math.Min(2 * Math.Pow(2, Math.Min(Math.Max(failures, 1) - 1, 16)), max);
                return window / 2 + random01 * window / 2;
            }

            // --- sync request

            public static JObject Platform(string software, string plugin, IEnumerable<string> actions, IEnumerable<string> groups)
            {
                return new JObject
                {
                    ["game"] = "rust",
                    ["software"] = software,
                    ["plugin"] = plugin,
                    ["auth_mode"] = "online",
                    ["capabilities"] = new JObject
                    {
                        ["actions"] = new JArray(actions),
                        ["groups"] = new JArray(groups.Take(200)),
                        ["link"] = true,
                        ["menu"] = new JObject
                        {
                            ["images"] = false, ["descriptions"] = true, ["html"] = false, ["qr"] = false,
                            ["colors"] = false, ["input"] = false,
                            ["max_items_per_page"] = MenuRows, ["max_title_len"] = 32,
                        },
                    },
                };
            }

            public static JObject BuildSync(JObject platform, long uptime, int maxPlayers, JObject metrics, JArray players,
                IEnumerable<Ack> acks, IEnumerable<JObject> events)
            {
                return new JObject
                {
                    ["platform"] = platform,
                    ["full"] = true,
                    ["uptime"] = uptime,
                    ["max_players"] = maxPlayers,
                    ["metrics"] = metrics,
                    ["players"] = players,
                    ["acks"] = JArray.FromObject(acks),
                    ["events"] = new JArray(events),
                };
            }

            public static JObject Event(string type, string id, long at, string playerId, string name, JObject data)
            {
                var ev = new JObject { ["type"] = type, ["id"] = id, ["at"] = at };
                if (playerId != null) ev["identity"] = Steam(playerId);
                if (name != null) ev["name"] = name;
                ev["data"] = data ?? new JObject();
                return ev;
            }

            // --- command queue

            public static Command ParseCommand(JObject json)
            {
                var id = json.Value<long?>("id");
                if (id == null) return null;

                var command = new Command
                {
                    Id = id.Value,
                    ClaimToken = json.Value<string>("claim_token"),
                    Kind = json.Value<string>("kind") ?? "action",
                    Text = json.Value<string>("command"),
                    Action = json.Value<string>("action"),
                    Args = json["args"] as JObject ?? new JObject(),
                    RequireOnline = json.Value<bool?>("require_online") ?? false,
                    Delay = Math.Max(0, json.Value<long?>("delay") ?? 0),
                };

                var player = json["player"] as JObject;
                var identity = player?["identity"] as JObject;
                if (identity != null && identity.Value<string>("type") == "steam" && IsSteamId(identity.Value<string>("value")))
                    command.PlayerId = identity.Value<string>("value");
                command.PlayerName = player?.Value<string>("name");

                var expires = json["expires_at"];
                if (expires != null && expires.Type == JTokenType.String) TryParseTime((string)expires, out command.ExpiresAt);

                return command;
            }

            public enum Receipt { Queued, Duplicate, AlreadyQueued }

            public static Receipt Receive(Store store, Command command, long now)
            {
                if (store.Done.ContainsKey(command.Id))
                {
                    AddAck(store, new Ack { Id = command.Id, ClaimToken = command.ClaimToken, Status = "done" });
                    return Receipt.Duplicate;
                }

                var queued = store.Queue.Find(c => c.Id == command.Id);
                if (queued != null)
                {
                    // Delivered again after the site's claim timeout: only the newest claim token is accepted.
                    queued.ClaimToken = command.ClaimToken;
                    return Receipt.AlreadyQueued;
                }

                command.ReceivedAt = now;
                store.Queue.Add(command);
                return Receipt.Queued;
            }

            /// Removes and returns the commands whose delay has passed; expired ones are answered here and never run.
            public static List<Command> TakeDue(Store store, long now)
            {
                var due = new List<Command>();
                foreach (var command in store.Queue.ToList())
                {
                    if (command.ExpiresAt > 0 && command.ExpiresAt <= now)
                    {
                        store.Queue.Remove(command);
                        Finish(store, command, Outcome.Failed("expired"), now);
                    }
                    else if (command.ReceivedAt + command.Delay <= now)
                    {
                        store.Queue.Remove(command);
                        due.Add(command);
                    }
                }

                return due;
            }

            public static void Finish(Store store, Command command, Outcome outcome, long now)
            {
                // The site re-offers an online-only command by the player list; a pause would hold it back after the join.
                var retryIn = outcome.Status == "deferred" && command.RequireOnline ? null : outcome.RetryIn;
                AddAck(store, new Ack { Id = command.Id, ClaimToken = command.ClaimToken, Status = outcome.Status, Reason = outcome.Reason, RetryIn = retryIn });

                // A plain failure is retried by the site and must run again; only final answers are remembered.
                if (outcome.Status == "done" || (outcome.Status == "failed" && IsTerminal(outcome.Reason)))
                    store.Done[command.Id] = now;
            }

            public static bool IsTerminal(string reason) => reason == "unsupported_action" || reason == "expired" || reason == "invalid_args";

            private static void AddAck(Store store, Ack ack)
            {
                store.Acks.Add(ack);
                if (store.Acks.Count > MaxAcks) store.Acks.RemoveRange(0, store.Acks.Count - MaxAcks);
            }

            public static bool Prune(Store store, long now)
            {
                var old = store.Done.Where(kv => now - kv.Value > DedupeSeconds).Select(kv => kv.Key).ToList();
                foreach (var id in old) store.Done.Remove(id);
                return old.Count > 0;
            }

            public static string GroupKey(string playerId, string group) => playerId + "|" + group.ToLowerInvariant();

            public static List<string> ExpiredGroups(Store store, long now) =>
                store.GroupUntil.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList();

            /// Why the site may not grant this group, or null: a protected name, or a permission that opens the server
            /// (Oxide's own oxide.* such as oxide.grant, or a plugin's *.admin).
            public static string PrivilegedGroup(string group, IEnumerable<string> protectedGroups, IEnumerable<string> permissions)
            {
                if (protectedGroups.Any(p => string.Equals(p.Trim(), group.Trim(), StringComparison.OrdinalIgnoreCase))) return "protected group";
                var perm = (permissions ?? Enumerable.Empty<string>()).FirstOrDefault(p =>
                    p.StartsWith("oxide.", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".admin", StringComparison.OrdinalIgnoreCase)
                    || p == "*" || p.EndsWith(".*", StringComparison.Ordinal));
                return perm == null ? null : "it holds " + perm;
            }

            /// The groups group.add grants: one it refuses as privileged is not offered to the site either.
            public static IEnumerable<string> Grantable(IEnumerable<string> groups, IEnumerable<string> protectedGroups, Func<string, IEnumerable<string>> permissions)
            {
                return groups.Where(g => PrivilegedGroup(g, protectedGroups, permissions(g)) == null);
            }

            /// Refused whatever the config says: server control, owners and moderators, and loading or granting through Oxide or Carbon.
            public static readonly string[] AlwaysBlocked =
            {
                "quit", "restart", "rcon.", "ownerid", "moderatorid", "removeowner", "removemoderator", "exec", "bind", "alias",
                "oxide.load", "oxide.reload", "oxide.unload", "oxide.grant", "oxide.group", "oxide.usergroup",
                "o.load", "o.reload", "o.unload", "o.grant", "o.group", "o.usergroup",
                "carbon.load", "carbon.reload", "carbon.unload", "carbon.grant", "carbon.group", "carbon.usergroup",
                "c.load", "c.reload", "c.unload", "c.grant", "c.group", "c.usergroup",
            };

            /// Returns the blacklist rule a console line breaks, or null. Every ';' or newline separated statement counts;
            /// a rule ending with a dot covers the whole command group ("rcon." → rcon.password, rcon.port, …).
            public static string FindBlocked(string line, IEnumerable<string> blacklist)
            {
                var rules = blacklist.Select(r => r.Trim().ToLowerInvariant()).Where(r => r.Length > 0).ToList();
                foreach (var raw in line.Split(new[] { ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    // Every control character counts as a space: "quit\v" must not slip past a rule for "quit".
                    var spaced = new string(raw.ToLowerInvariant().Replace("\"", "").Select(c => c <= ' ' || c == '\x7f' ? ' ' : c).ToArray());
                    var statement = string.Join(" ", spaced.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
                    // "global.quit" is the same command as "quit".
                    if (statement.StartsWith("global.", StringComparison.Ordinal)) statement = statement.Substring(7);
                    foreach (var rule in rules)
                        if (statement == rule || statement.StartsWith(rule + " ", StringComparison.Ordinal)
                            || (rule.EndsWith(".", StringComparison.Ordinal) && statement.StartsWith(rule, StringComparison.Ordinal)))
                            return rule;
                }

                return null;
            }

            // --- item delivery

            public const int MaxItemStacks = 100;

            public class ItemGift
            {
                public string Item;
                public int Amount = 1;
                public ulong Skin;
                public bool Blueprint;
                public string Name;
                public bool Drop;
            }

            /// false = the arguments are wrong and the command can never succeed.
            public static bool ParseItemGift(Command command, out ItemGift gift)
            {
                gift = new ItemGift { Item = (command.Arg("item") ?? "").Trim() };
                if (gift.Item.Length == 0 || gift.Item.Length > 64) return false;

                var amount = command.Arg("amount");
                if (amount != null && (!int.TryParse(amount, NumberStyles.Integer, CultureInfo.InvariantCulture, out gift.Amount) || gift.Amount < 1)) return false;

                var skin = command.Arg("skin");
                if (!string.IsNullOrEmpty(skin) && !ulong.TryParse(skin, NumberStyles.None, CultureInfo.InvariantCulture, out gift.Skin)) return false;

                var blueprint = (command.Arg("blueprint") ?? "").ToLowerInvariant();
                gift.Blueprint = blueprint == "true" || blueprint == "1";

                var onFull = command.Arg("on_full") ?? "defer";
                if (onFull != "defer" && onFull != "drop") return false;
                gift.Drop = onFull == "drop";

                var name = command.Arg("name");
                if (!string.IsNullOrWhiteSpace(name)) gift.Name = name.Length > 64 ? name.Substring(0, 64) : name;
                return true;
            }

            /// Sizes of the stacks an amount splits into; null when it would take more stacks than one delivery may create.
            public static List<int> Stacks(int amount, int stackSize)
            {
                if (amount < 1) return null;
                stackSize = Math.Max(1, stackSize);
                if ((amount - 1) / stackSize + 1 > MaxItemStacks) return null;

                var stacks = new List<int>();
                for (var left = amount; left > 0; left -= stackSize) stacks.Add(Math.Min(left, stackSize));
                return stacks;
            }

            public static int StacksThatFit(int stacks, int freeSlots) => Math.Max(0, Math.Min(stacks, freeSlots));

            // --- menu

            public class MenuRow
            {
                public string Id;
                public string Type;
                public string Label;
                public string Price;
                public string Reason;
                public bool Disabled;
                public bool Value;
                public bool Selectable => Type != "info" && !Disabled;
            }

            public static JObject MenuChild(JObject page, string id)
            {
                var items = page == null ? null : page["items"] as JArray;
                return items == null ? null : items.OfType<JObject>().FirstOrDefault(i => i.Value<string>("id") == id);
            }

            /// Walks the opened pages from the root; a page that no longer exists cuts the path there.
            public static JObject MenuPage(JObject root, List<string> path)
            {
                var page = root;
                for (var i = 0; i < path.Count; i++)
                {
                    var next = MenuChild(page, path[i]);
                    if (next == null || next.Value<string>("type") != "page")
                    {
                        path.RemoveRange(i, path.Count - i);
                        break;
                    }

                    page = next;
                }

                return page;
            }

            /// Lines of a page; an entry of a type this version does not know is left out rather than shown wrongly.
            public static List<MenuRow> MenuRowsOf(JObject page)
            {
                var rows = new List<MenuRow>();
                var items = page == null ? null : page["items"] as JArray;
                if (items == null) return rows;

                foreach (var item in items.OfType<JObject>())
                {
                    var type = item.Value<string>("type");
                    var id = item.Value<string>("id");
                    if (string.IsNullOrEmpty(id) || (type != "page" && type != "button" && type != "info" && type != "toggle")) continue;

                    rows.Add(new MenuRow
                    {
                        Id = id,
                        Type = type,
                        Label = Text(item["label"]) ?? Text(item["label_short"]) ?? id,
                        Price = type == "button" ? Text(item["price_label"]) : null,
                        Reason = Text(item["reason"]),
                        Disabled = (type == "button" || type == "toggle") && Flag(item["disabled"]),
                        Value = type == "toggle" && Flag(item["value"]),
                    });
                }

                return rows;
            }

            public static List<MenuRow> MenuSlice(List<MenuRow> rows, ref int page, out int pages)
            {
                pages = Math.Max(1, (rows.Count + MenuRows - 1) / MenuRows);
                page = Math.Max(0, Math.Min(page, pages - 1));
                return rows.Skip(page * MenuRows).Take(MenuRows).ToList();
            }

            private static string Text(JToken token)
                => token is JValue && token.Type != JTokenType.Null ? Convert.ToString(((JValue)token).Value, CultureInfo.InvariantCulture) : null;

            private static bool Flag(JToken token)
            {
                if (token == null) return false;
                if (token.Type == JTokenType.Boolean) return (bool)token;
                if (token.Type == JTokenType.Integer) return (long)token != 0;
                return token.Type == JTokenType.String && ((string)token == "1" || (string)token == "true");
            }

            // --- events

            /// Events wait here for the next sync. The batch in flight is kept as is until the site answers.
            public class EventBuffer
            {
                private const int Capacity = 5000;
                private readonly List<JObject> _waiting = new List<JObject>();
                private List<JObject> _batch;

                public long Dropped { get; private set; }
                public int Count => _waiting.Count + (_batch?.Count ?? 0);

                public void Add(JObject ev)
                {
                    _waiting.Add(ev);
                    if (_waiting.Count <= Capacity) return;
                    Dropped += _waiting.Count - Capacity;
                    _waiting.RemoveRange(0, _waiting.Count - Capacity);
                }

                public List<JObject> Batch()
                {
                    if (_batch != null) return _batch;
                    _batch = _waiting.Take(BatchSize).ToList();
                    _waiting.RemoveRange(0, _batch.Count);
                    return _batch;
                }

                public void Confirm() => _batch = null;

                public List<JObject> Drain()
                {
                    var all = (_batch ?? new List<JObject>()).Concat(_waiting).ToList();
                    _batch = null;
                    _waiting.Clear();
                    return all;
                }
            }

            /// What each player did since their last player.stats: deltas, never totals.
            public class StatsBook
            {
                public const long MaxCounter = 999999999;
                private readonly Dictionary<string, Dictionary<string, long>> _open = new Dictionary<string, Dictionary<string, long>>();
                private readonly Dictionary<string, int> _spans = new Dictionary<string, int>();

                public void Add(string playerId, string word, long amount)
                {
                    if (amount <= 0) return;
                    Dictionary<string, long> counters;
                    if (!_open.TryGetValue(playerId, out counters)) _open[playerId] = counters = new Dictionary<string, long>();
                    long value;
                    counters.TryGetValue(word, out value);
                    counters[word] = Math.Min(MaxCounter, value + amount);
                }

                /// One event per player with something to tell (or only `playerId`); the id names the run, the player and the span.
                public List<JObject> Cut(string run, long at, string playerId)
                {
                    var events = new List<JObject>();
                    foreach (var id in playerId == null ? _open.Keys.ToList() : new List<string> { playerId })
                    {
                        Dictionary<string, long> counters;
                        if (!_open.TryGetValue(id, out counters)) continue;
                        _open.Remove(id);
                        int span;
                        _spans.TryGetValue(id, out span);
                        _spans[id] = ++span;
                        events.Add(Event("player.stats", "s-" + run + "-" + id + "-" + span, at, id, null, new JObject { ["counters"] = JObject.FromObject(counters) }));
                    }

                    return events;
                }
            }

            /// Sanctions this plugin applied for the site, so the game's own "banned" notification is not reported as new.
            public class EchoBook
            {
                private const long Window = 30;
                private readonly Dictionary<string, KeyValuePair<string, long>> _marks = new Dictionary<string, KeyValuePair<string, long>>();

                public void Mark(string playerId, string kind, string change, string reference, long now)
                    => _marks[playerId + "|" + kind + "|" + change] = new KeyValuePair<string, long>(string.IsNullOrEmpty(reference) ? null : reference, now + Window);

                /// true = the change was ours; `reference` is the site's handle to send back, or null to stay silent.
                public bool Take(string playerId, string kind, string change, long now, out string reference)
                {
                    reference = null;
                    var key = playerId + "|" + kind + "|" + change;
                    KeyValuePair<string, long> mark;
                    if (!_marks.TryGetValue(key, out mark)) return false;
                    _marks.Remove(key);
                    if (mark.Value < now) return false;
                    reference = mark.Key;
                    return true;
                }
            }

            /// The last chat lines of every online player, kept in memory only and sent only as the context of a report
            /// about that player, and the reports each player sent recently.
            public class ReportBook
            {
                public const int MaxLine = 200;
                // The site refuses data over 16 KB of JSON with non-ASCII escaped (6 bytes a char): 10 full Cyrillic lines still fit.
                public const int MaxChatLines = 10;
                public const long ChatSeconds = 300;
                public int ChatLines = 10;
                public int SameTargetSeconds = 300;
                public int MaxReports = 3;
                public int WindowSeconds = 600;

                private class Line
                {
                    public long At;
                    public string Text;
                    public bool Team;
                }

                private readonly Dictionary<string, Queue<Line>> _chat = new Dictionary<string, Queue<Line>>();
                private readonly Dictionary<string, List<KeyValuePair<string, long>>> _sent = new Dictionary<string, List<KeyValuePair<string, long>>>();

                public void Chat(string playerId, string text, bool team, long now)
                {
                    text = text?.Trim();
                    // A chat command (a /link code) is never anyone's context, whatever the framework passes on.
                    if (ChatLines <= 0 || string.IsNullOrEmpty(text) || text[0] == '/') return;
                    // Not in the middle of a surrogate pair: half an emoji is not valid text.
                    if (text.Length > MaxLine) text = text.Substring(0, char.IsHighSurrogate(text[MaxLine - 1]) ? MaxLine - 1 : MaxLine);

                    Queue<Line> lines;
                    if (!_chat.TryGetValue(playerId, out lines)) _chat[playerId] = lines = new Queue<Line>();
                    lines.Enqueue(new Line { At = now, Text = text, Team = team });
                    while (lines.Count > ChatLines) lines.Dequeue();
                }

                public void Forget(string playerId) => _chat.Remove(playerId);

                /// 0 = the report may go; otherwise the seconds left, and `sameTarget` tells which limit holds it.
                public long Wait(string reporter, string target, long now, out bool sameTarget)
                {
                    sameTarget = false;
                    List<KeyValuePair<string, long>> sent;
                    if (!_sent.TryGetValue(reporter, out sent)) return 0;
                    sent.RemoveAll(s => now - s.Value >= Math.Max(SameTargetSeconds, WindowSeconds));

                    var last = sent.Where(s => s.Key == target).Select(s => (long?)s.Value).Max();
                    if (last != null && now - last.Value < SameTargetSeconds)
                    {
                        sameTarget = true;
                        return SameTargetSeconds - (now - last.Value);
                    }

                    var recent = sent.Where(s => now - s.Value < WindowSeconds).Select(s => s.Value).ToList();
                    return recent.Count >= Math.Max(1, MaxReports) ? WindowSeconds - (now - recent.Min()) : 0;
                }

                public void Sent(string reporter, string target, long now)
                {
                    List<KeyValuePair<string, long>> sent;
                    if (!_sent.TryGetValue(reporter, out sent)) _sent[reporter] = sent = new List<KeyValuePair<string, long>>();
                    sent.Add(new KeyValuePair<string, long>(target, now));
                }

                /// `data` of chat.report; Rust has no matches, so no match_id, round or tick.
                public JObject Report(string target, string targetName, string reason, string map, long now)
                {
                    var chat = new JArray();
                    Queue<Line> lines;
                    if (_chat.TryGetValue(target, out lines))
                        foreach (var line in lines.Where(l => now - l.At < ChatSeconds))
                            chat.Add(new JObject
                            {
                                ["at"] = DateTimeOffset.FromUnixTimeSeconds(line.At).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                                ["text"] = line.Text,
                                ["team"] = line.Team,
                            });

                    var data = new JObject
                    {
                        ["target"] = Steam(target),
                        ["target_name"] = targetName ?? "",
                        ["reason"] = reason ?? "",
                        ["recent_chat"] = chat,
                    };
                    if (!string.IsNullOrEmpty(map)) data["map"] = map;
                    return data;
                }
            }
        }
        // </core>

        #endregion
    }
}
