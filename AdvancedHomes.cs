using System;
using System.Collections.Generic;
using System.Linq;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Core.Libraries.Covalence;
using Oxide.Game.Rust.Cui;
using UnityEngine;
using Newtonsoft.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections;

namespace Oxide.Plugins
{
    [Info("AdvancedHomes", "AliGhasab", "1.0.0")]
    [Description("Home/TP system with modern UI, themes, clan sharing, Discord logging, and admin tools.")]
    public class AdvancedHomes : CovalencePlugin
    {
        #region Plugins & References
        [PluginReference] private Plugin Clans; // optional dependency: https://umod.org/plugins/clans
        [PluginReference] private Plugin ZoneManager; // optional: for blocked zones
        [PluginReference] private Plugin ImageLibrary; // optional: for custom icons
        #endregion

        #region Data Models
        private StoredData data;
        private const string DataFile = "AdvancedHomes_Data_v1";

        private class StoredData
        {
            public Dictionary<string, PlayerData> Players = new Dictionary<string, PlayerData>();
        }

        private class PlayerData
        {
            public string UserId;
            public Dictionary<string, HomePoint> Homes = new Dictionary<string, HomePoint>(StringComparer.OrdinalIgnoreCase);
            public double LastTeleport; // realtime since epoch
            public string Theme = "dark"; // user-selected UI theme
        }

        private class HomePoint
        {
            public string Name;
            public Vector3 Position;
            public ulong CreatedAt;
            public bool SharedToClan;
        }
        #endregion

        #region Configuration
        private PluginConfig config;
        private const string ConfigFileVersion = "1.0.0";

        private class PluginConfig
        {
            public string Version = ConfigFileVersion;
            public int DefaultMaxHomes = 2;
            public int VipMaxHomes = 5;
            public float CooldownSeconds = 300f;
            public int TeleportCountdown = 8; // seconds to stand still
            public bool BlockWhenBuildingBlocked = true;
            public bool RequireToolCupboardAuthorization = false;
            public bool EscapeCombatBlocked = true;
            public float MaxSetHeightFromGround = 5f;
            public float SafeZoneExtraRadius = 20f;
            public bool AllowClanShare = true;
            public bool UseZoneManagerBlock = true;
            public List<string> BlockedZoneIds = new List<string>();
            public bool LogToDiscord = false;
            public string DiscordWebhook = "";
            public string UiFont = "RobotoCondensed-Bold.ttf";
            public Dictionary<string, Theme> Themes = new Dictionary<string, Theme>
            {
                ["dark"] = new Theme
                {
                    Name = "Dark",
                    Primary = "#111820DD",
                    Accent = "#3AA6FF",
                    Text = "#FFFFFF",
                    Subtle = "#00000080",
                    Danger = "#FF4D4D"
                },
                ["rgb"] = new Theme
                {
                    Name = "RGB",
                    Primary = "#0E0E10DD",
                    Accent = "gradient(rgb)",
                    Text = "#FFFFFF",
                    Subtle = "#00000080",
                    Danger = "#FF4D4D"
                }
            };
            public string HomeIconUrl = "https://i.imgur.com/9b3yP6C.png"; // fallback if ImageLibrary not used
        }

        private class Theme
        {
            public string Name;
            public string Primary;
            public string Accent;
            public string Text;
            public string Subtle;
            public string Danger;
        }

        protected override void LoadDefaultConfig()
        {
            config = new PluginConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                config = Config.ReadObject<PluginConfig>();
                if (config.Version != ConfigFileVersion)
                {
                    PrintWarning($"Config version mismatch (have {config.Version}, expected {ConfigFileVersion}). Auto-upgrading.");
                    config.Version = ConfigFileVersion;
                    SaveConfig();
                }
            }
            catch
            {
                PrintError("Config corrupt or missing. Creating new.");
                LoadDefaultConfig();
            }
        }

        protected override void SaveConfig() => Config.WriteObject(config, true);
        #endregion

        #region Permissions
        private const string PermUse = "advancedhomes.use";
        private const string PermVip = "advancedhomes.vip";
        private const string PermAdmin = "advancedhomes.admin";
        private const string PermBypassCooldown = "advancedhomes.bypasscooldown";
        private const string PermBypassZone = "advancedhomes.bypasszone";
        #endregion

        #region Lang
        private void LoadLang()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["NoPermission"] = "شما دسترسی لازم را ندارید.",
                ["SyntaxSet"] = "استفاده: /home set <نام>",
                ["SyntaxRemove"] = "استفاده: /home remove <نام>",
                ["SyntaxTp"] = "استفاده: /home tp <نام>",
                ["HomeNameExists"] = "خانه‌ای با این نام وجود دارد.",
                ["HomeNameMissing"] = "نام خانه یافت نشد.",
                ["HomeSetSuccess"] = "خانه {0} با موفقیت ذخیره شد.",
                ["HomeRemoved"] = "خانه {0} حذف شد.",
                ["HomeLimit"] = "به حداکثر تعداد خانه‌ها رسیدید ({0}).",
                ["TpCooldown"] = "برای تلپورت باید {0} ثانیه دیگر صبر کنید.",
                ["TpStarted"] = "تلپورت در حال آماده‌سازی است... {0} ثانیه تکان نخورید!",
                ["TpInterrupted"] = "تلپورت لغو شد چون حرکت کردید یا آسیب دیدید.",
                ["TpSuccess"] = "به خانه {0} منتقل شدید.",
                ["BlockedHere"] = "در این مکان اجازه‌ی تنظیم خانه ندارید.",
                ["AdminOpened"] = "پنل مدیریت باز شد.",
                ["ListHeader"] = "خانه‌های شما:",
                ["None"] = "— بدون خانه —",
                ["ClanShared"] = "اشتراک‌گذاری با کلن: {0}",
                ["ThemeChanged"] = "تم شما به {0} تغییر کرد.",
            }, this);
        }
        #endregion

        #region Hooks
        private void Init()
        {
            LoadLang();
            permission.RegisterPermission(PermUse, this);
            permission.RegisterPermission(PermVip, this);
            permission.RegisterPermission(PermAdmin, this);
            permission.RegisterPermission(PermBypassCooldown, this);
            permission.RegisterPermission(PermBypassZone, this);

            data = Interface.Oxide.DataFileSystem.ReadObject<StoredData>(DataFile) ?? new StoredData();

            AddCovalenceCommand(new[] {"home", "homes"}, nameof(CmdHome));
        }

        private void OnServerSave() => SaveData();
        private void Unload()
        {
            foreach (var b in BasePlayer.activePlayerList)
                DestroyUi(b);
            SaveData();
        }
        #endregion

        #region Helpers
        private void SaveData() => Interface.Oxide.DataFileSystem.WriteObject(DataFile, data, true);

        private PlayerData GetPlayerData(IPlayer iplayer)
        {
            if (!data.Players.TryGetValue(iplayer.Id, out var p))
            {
                p = new PlayerData { UserId = iplayer.Id, LastTeleport = 0, Theme = "dark" };
                data.Players[iplayer.Id] = p;
            }
            return p;
        }

        private int GetMaxHomes(IPlayer player)
        {
            return player.HasPermission(PermVip) ? config.VipMaxHomes : config.DefaultMaxHomes;
        }

        private bool IsBlockedByZone(Vector3 pos, IPlayer player)
        {
            if (player.HasPermission(PermBypassZone)) return false;
            if (!config.UseZoneManagerBlock || ZoneManager == null) return false;
            try
            {
                var zones = ZoneManager?.Call("GetZonesAtPosition", pos) as List<string>;
                if (zones == null || zones.Count == 0) return false;
                return zones.Any(z => config.BlockedZoneIds.Contains(z));
            }
            catch { }
            return false;
        }

        private bool IsBuildingBlocked(Vector3 pos)
        {
            if (!config.BlockWhenBuildingBlocked) return false;
            var blocked = BuildingBlock.FindBuildingBlock(pos, 3f);
            return blocked != null && blocked.IsBuildingBlocked();
        }

        private bool IsAuthorizedTC(Vector3 pos, BasePlayer player)
        {
            if (!config.RequireToolCupboardAuthorization) return true;
            var ent = BaseNetworkable.serverEntities.OfType<BuildingPrivlidge>()
                .Where(tc => Vector3.Distance(tc.transform.position, pos) <= tc.maxAuthAllowed)
                .OrderBy(tc => Vector3.Distance(tc.transform.position, pos))
                .FirstOrDefault();
            if (ent == null) return false;
            return ent.IsAuthed(player);
        }

        private bool InCombat(BasePlayer player)
        {
            if (!config.EscapeCombatBlocked) return false;
            return player.SecondsSinceAttacked < 30f; // simple combat check
        }
        #endregion

        #region Commands
        private void CmdHome(IPlayer iplayer, string command, string[] args)
        {
            if (!iplayer.HasPermission(PermUse)) { iplayer.Reply(Lang("NoPermission", iplayer.Id)); return; }
            var bp = iplayer.Object as BasePlayer;
            if (bp == null) return;

            if (args.Length == 0)
            {
                OpenUi(bp);
                return;
            }

            switch (args[0].ToLower())
            {
                case "set":
                    if (args.Length < 2) { iplayer.Reply(Lang("SyntaxSet", iplayer.Id)); return; }
                    SetHome(iplayer, bp, string.Join(" ", args.Skip(1)));
                    break;
                case "remove":
                case "del":
                    if (args.Length < 2) { iplayer.Reply(Lang("SyntaxRemove", iplayer.Id)); return; }
                    RemoveHome(iplayer, string.Join(" ", args.Skip(1)));
                    break;
                case "tp":
                case "go":
                    if (args.Length < 2) { iplayer.Reply(Lang("SyntaxTp", iplayer.Id)); return; }
                    TeleportToHome(iplayer, bp, string.Join(" ", args.Skip(1)));
                    break;
                case "list":
                    ListHomes(iplayer);
                    break;
                case "theme":
                    if (args.Length < 2) { iplayer.Reply($"تم‌های موجود: {string.Join(", ", config.Themes.Keys)}"); return; }
                    ChangeTheme(iplayer, args[1]);
                    break;
                case "admin":
                    if (!iplayer.HasPermission(PermAdmin)) { iplayer.Reply(Lang("NoPermission", iplayer.Id)); return; }
                    OpenAdminUi(bp);
                    iplayer.Reply(Lang("AdminOpened", iplayer.Id));
                    break;
                default:
                    iplayer.Reply("/home set|remove|tp|list|theme|admin");
                    break;
            }
        }
        #endregion

        #region Core Logic
        private void SetHome(IPlayer iplayer, BasePlayer bp, string name)
        {
            var p = GetPlayerData(iplayer);
            if (p.Homes.ContainsKey(name)) { iplayer.Reply(Lang("HomeNameExists", iplayer.Id)); return; }

            if (p.Homes.Count >= GetMaxHomes(iplayer)) { iplayer.Reply(string.Format(Lang("HomeLimit", iplayer.Id), GetMaxHomes(iplayer))); return; }

            var pos = bp.transform.position;
            if (IsBlockedByZone(pos, iplayer) || IsBuildingBlocked(pos) || InSafeZone(pos) || GroundTooHigh(pos) || (config.RequireToolCupboardAuthorization && !IsAuthorizedTC(pos, bp)))
            {
                iplayer.Reply(Lang("BlockedHere", iplayer.Id));
                return;
            }

            var hp = new HomePoint { Name = name, Position = pos, CreatedAt = (ulong)EpochNow(), SharedToClan = false };
            p.Homes[name] = hp;
            SaveData();
            iplayer.Reply(string.Format(Lang("HomeSetSuccess", iplayer.Id), name));
            LogDiscord($":house: **{iplayer.Name}** set home **{Escape(name)}** at {FormatVector(pos)}");
            SendTip(bp, $"خانه <b>{Escape(name)}</b> ذخیره شد.");
        }

        private void RemoveHome(IPlayer iplayer, string name)
        {
            var p = GetPlayerData(iplayer);
            if (!p.Homes.Remove(name)) { iplayer.Reply(Lang("HomeNameMissing", iplayer.Id)); return; }
            SaveData();
            iplayer.Reply(string.Format(Lang("HomeRemoved", iplayer.Id), name));
            LogDiscord($":x: **{iplayer.Name}** removed home **{Escape(name)}**");
        }

        private void ListHomes(IPlayer iplayer)
        {
            var p = GetPlayerData(iplayer);
            if (p.Homes.Count == 0) { iplayer.Reply(Lang("None", iplayer.Id)); return; }
            var sb = new StringBuilder();
            sb.AppendLine(Lang("ListHeader", iplayer.Id));
            foreach (var kv in p.Homes.OrderBy(k => k.Key))
            {
                var hp = kv.Value;
                sb.AppendLine($"- {hp.Name} ({FormatVector(hp.Position)}) {(hp.SharedToClan ? "[کلن]" : "")}");
            }
            iplayer.Reply(sb.ToString());
        }

        private void TeleportToHome(IPlayer iplayer, BasePlayer bp, string name)
        {
            var p = GetPlayerData(iplayer);
            if (!p.Homes.TryGetValue(name, out var hp)) { iplayer.Reply(Lang("HomeNameMissing", iplayer.Id)); return; }

            if (!iplayer.HasPermission(PermBypassCooldown))
            {
                var wait = p.LastTeleport + config.CooldownSeconds - EpochNow();
                if (wait > 0)
                {
                    iplayer.Reply(string.Format(Lang("TpCooldown", iplayer.Id), Mathf.CeilToInt((float)wait)));
                    return;
                }
            }

            if (config.EscapeCombatBlocked && InCombat(bp))
            {
                iplayer.Reply("در حالت نبرد نمی‌توانید تلپورت کنید.");
                return;
            }

            StartCoroutine(DoTeleportCountdown(iplayer, bp, hp));
        }

        private IEnumerator DoTeleportCountdown(IPlayer iplayer, BasePlayer bp, HomePoint hp)
        {
            var seconds = Math.Max(0, config.TeleportCountdown);
            if (seconds > 0)
            {
                var startPos = bp.transform.position;
                SendToast(bp, string.Format(Lang("TpStarted", iplayer.Id), seconds));
                for (int i = seconds; i > 0; i--)
                {
                    if (bp == null || bp.IsDead() || bp.transform.position.Distance(startPos) > 0.3f || bp.SecondsSinceAttacked < 2f)
                    {
                        SendToast(bp, Lang("TpInterrupted", iplayer.Id));
                        yield break;
                    }
                    SendProgress(bp, 1f - (i - 1) / (float)seconds, $"{i}");
                    yield return new WaitForSeconds(1f);
                }
            }

            var success = TeleportPlayer(bp, hp.Position);
            if (!success) yield break;
            var pd = GetPlayerData(iplayer);
            pd.LastTeleport = EpochNow();
            iplayer.Reply(string.Format(Lang("TpSuccess", iplayer.Id), hp.Name));
            LogDiscord($":zap: **{iplayer.Name}** teleported to **{Escape(hp.Name)}** {FormatVector(hp.Position)}");
            yield break;
        }

        private bool TeleportPlayer(BasePlayer player, Vector3 pos)
        {
            if (player == null || player.IsDead()) return false;
            player.MovePosition(pos);
            player.ClientRPCPlayer(null, player, "ForcePositionTo", pos);
            player.SendNetworkUpdateImmediate();
            player.UpdateNetworkGroup();
            player.SetPlayerFlag(BasePlayer.PlayerFlags.ReceivingSnapshot, true);
            player.ClientRPCPlayer(null, player, "StartLoading");
            player.SendFullSnapshot();
            return true;
        }
        #endregion

        #region Clan / Share Helpers
        private string GetClanOf(string userId)
        {
            if (!config.AllowClanShare || Clans == null) return null;
            try
            {
                return Clans.Call("GetClanOf", userId) as string;
            }
            catch { return null; }
        }
        #endregion

        #region UI
        private const string UiRoot = "AdvHomes.UI";
        private const string UiToast = "AdvHomes.Toast";
        private const string UiProgress = "AdvHomes.Progress";

        private void OpenUi(BasePlayer player)
        {
            DestroyUi(player);
            var p = GetPlayerData(player.IPlayer);
            var theme = GetTheme(p.Theme);

            var cui = new CuiElementContainer();

            // dim background
            cui.Add(new CuiElement
            {
                Name = UiRoot,
                Parent = "Overlay",
                Components =
                {
                    new CuiImageComponent{ Color = ColorHex(theme.Subtle) },
                    new CuiRectTransformComponent{ AnchorMin = "0 0", AnchorMax = "1 1" },
                    new CuiNeedsCursorComponent()
                }
            });

            // main panel
            var panel = cui.Add(new CuiPanel
            {
                Image = { Color = ColorHex(theme.Primary) },
                RectTransform = { AnchorMin = "0.25 0.18", AnchorMax = "0.75 0.80" },
                CursorEnabled = true
            }, UiRoot);

            // Title
            cui.Add(new CuiLabel
            {
                Text = { Text = "Homes ", FontSize = 18, Align = TextAnchor.MiddleLeft, Color = theme.Text },
                RectTransform = { AnchorMin = "0.03 0.92", AnchorMax = "0.5 0.98" }
            }, panel);

            // Close button
            cui.Add(Button(panel, "0.95 0.94", "0.99 0.98", "✕", () => DestroyUi(player), theme));

            // List homes
            var list = GetPlayerData(player.IPlayer).Homes.OrderBy(k => k.Key).ToList();
            var i = 0;
            foreach (var kv in list)
            {
                var yMin = 0.83f - i * 0.08f;
                var yMax = yMin + 0.07f;
                if (yMin < 0.10f) break;
                var row = cui.Add(new CuiPanel
                {
                    Image = { Color = ColorHex("#00000055") },
                    RectTransform = { AnchorMin = $"0.03 {yMin}", AnchorMax = $"0.97 {yMax}" }
                }, panel);

                // name
                cui.Add(new CuiLabel
                {
                    Text = { Text = kv.Key, FontSize = 14, Align = TextAnchor.MiddleLeft, Color = theme.Text },
                    RectTransform = { AnchorMin = "0.02 0.1", AnchorMax = "0.40 0.9" }
                }, row);

                // TP button
                cui.Add(Button(row, "0.42 0.15", "0.55 0.85", "TP", () => TeleportToHome(player.IPlayer, player, kv.Key), theme));

                // Remove
                cui.Add(Button(row, "0.57 0.15", "0.70 0.85", "Remove", () => { RemoveHome(player.IPlayer, kv.Key); OpenUi(player); }, theme, danger:true));

                // Share toggle (clan)
                if (config.AllowClanShare)
                {
                    var shared = kv.Value.SharedToClan;
                    cui.Add(Button(row, "0.72 0.15", "0.90 0.85", shared ? "Unshare" : "Share (Clan)", () => {
                        var pd = GetPlayerData(player.IPlayer);
                        pd.Homes[kv.Key].SharedToClan = !shared; SaveData(); OpenUi(player);
                    }, theme));
                }

                i++;
            }

            // Add new home field - simplified: uses chat command hint
            cui.Add(new CuiLabel
            {
                Text = { Text = "برای ساختن خانه: /home set <name>", FontSize = 12, Align = TextAnchor.MiddleCenter, Color = theme.Text },
                RectTransform = { AnchorMin = "0.03 0.05", AnchorMax = "0.97 0.09" }
            }, panel);

            // Theme buttons
            float x = 0.03f;
            foreach (var key in config.Themes.Keys)
            {
                var keyLocal = key; // capture
                cui.Add(Button(panel, $"{x} 0.90", $"{x + 0.08f} 0.96", key.ToUpper(), () => { ChangeTheme(player.IPlayer, keyLocal); OpenUi(player); }, theme));
                x += 0.09f;
            }

            CuiHelper.AddUi(player, cui);
        }

        private void OpenAdminUi(BasePlayer player)
        {
            DestroyUi(player);
            var theme = GetTheme(GetPlayerData(player.IPlayer).Theme);
            var cui = new CuiElementContainer();

            cui.Add(new CuiElement
            {
                Name = UiRoot,
                Parent = "Overlay",
                Components =
                {
                    new CuiImageComponent{ Color = ColorHex(theme.Subtle) },
                    new CuiRectTransformComponent{ AnchorMin = "0 0", AnchorMax = "1 1" },
                    new CuiNeedsCursorComponent()
                }
            });

            var panel = cui.Add(new CuiPanel
            {
                Image = { Color = ColorHex(theme.Primary) },
                RectTransform = { AnchorMin = "0.22 0.14", AnchorMax = "0.78 0.86" },
                CursorEnabled = true
            }, UiRoot);

            // title
            cui.Add(new CuiLabel
            {
                Text = { Text = "AdvancedHomes • Admin", FontSize = 18, Align = TextAnchor.MiddleLeft, Color = theme.Text },
                RectTransform = { AnchorMin = "0.03 0.92", AnchorMax = "0.5 0.98" }
            }, panel);

            // close
            cui.Add(Button(panel, "0.95 0.94", "0.99 0.98", "✕", () => DestroyUi(player), theme));

            // quick toggles preview (static - edit via config.json)
            var lines = new[]
            {
                $"DefaultMaxHomes: {config.DefaultMaxHomes}",
                $"VipMaxHomes: {config.VipMaxHomes}",
                $"CooldownSeconds: {config.CooldownSeconds}",
                $"TeleportCountdown: {config.TeleportCountdown}",
                $"BlockWhenBuildingBlocked: {config.BlockWhenBuildingBlocked}",
                $"RequireTC: {config.RequireToolCupboardAuthorization}",
                $"AllowClanShare: {config.AllowClanShare}",
                $"LogToDiscord: {config.LogToDiscord}"
            };
            var sb = string.Join("\n", lines);
            cui.Add(new CuiLabel
            {
                Text = { Text = sb, FontSize = 14, Align = TextAnchor.UpperLeft, Color = theme.Text },
                RectTransform = { AnchorMin = "0.04 0.10", AnchorMax = "0.96 0.90" }
            }, panel);

            CuiHelper.AddUi(player, cui);
        }

        private void DestroyUi(BasePlayer player)
        {
            CuiHelper.DestroyUi(player, UiRoot);
            CuiHelper.DestroyUi(player, UiToast);
            CuiHelper.DestroyUi(player, UiProgress);
        }

        private void SendTip(BasePlayer player, string text)
        {
            // GameTip style (simple)
            player.SendConsoleCommand("gametip.showtip", text);
        }

        private void SendToast(BasePlayer player, string text)
        {
            CuiHelper.DestroyUi(player, UiToast);
            var theme = GetTheme(GetPlayerData(player.IPlayer).Theme);
            var cui = new CuiElementContainer();
            var panel = cui.Add(new CuiPanel
            {
                Image = { Color = ColorHex(theme.Primary) },
                RectTransform = { AnchorMin = "0.38 0.87", AnchorMax = "0.62 0.94" },
                CursorEnabled = false
            }, "Overlay", UiToast);
            cui.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = 12, Align = TextAnchor.MiddleCenter, Color = theme.Text },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, panel);
            CuiHelper.AddUi(player, cui);
            timer.Once(3f, () => CuiHelper.DestroyUi(player, UiToast));
        }

        private void SendProgress(BasePlayer player, float progress, string label)
        {
            CuiHelper.DestroyUi(player, UiProgress);
            var theme = GetTheme(GetPlayerData(player.IPlayer).Theme);
            var cui = new CuiElementContainer();
            var panel = cui.Add(new CuiPanel
            {
                Image = { Color = ColorHex(theme.Subtle) },
                RectTransform = { AnchorMin = "0.40 0.80", AnchorMax = "0.60 0.85" },
                CursorEnabled = false
            }, "Overlay", UiProgress);

            // bar background
            var barBg = cui.Add(new CuiPanel
            {
                Image = { Color = ColorHex("#00000088") },
                RectTransform = { AnchorMin = "0.05 0.20", AnchorMax = "0.95 0.60" }
            }, panel);

            // bar fill
            cui.Add(new CuiPanel
            {
                Image = { Color = ColorHex(ResolveAccent(theme)) },
                RectTransform = { AnchorMin = "0 0", AnchorMax = $"{Mathf.Clamp01(progress)} 1" }
            }, barBg);

            cui.Add(new CuiLabel
            {
                Text = { Text = label, FontSize = 12, Align = TextAnchor.MiddleCenter, Color = theme.Text },
                RectTransform = { AnchorMin = "0.05 0.62", AnchorMax = "0.95 0.97" }
            }, panel);

            CuiHelper.AddUi(player, cui);
            if (progress >= 1f) timer.Once(1f, () => CuiHelper.DestroyUi(player, UiProgress));
        }

        private string ResolveAccent(Theme theme)
        {
            if (theme.Accent.StartsWith("gradient"))
                return "#3AA6FF"; // gradients not directly supported in Cui; fallback to accent base
            return theme.Accent;
        }

        private static CuiButton Button(string parent, string min, string max, string text, Action onClick, Theme theme, bool danger = false)
        {
            var cmd = Instance.RegisterUiCallback(onClick);
            return new CuiButton
            {
                Button = { Color = ColorHex(danger ? theme.Danger : ResolveAccent(theme)), Command = cmd, FadeIn = 0f },
                Text = { Text = text, Align = TextAnchor.MiddleCenter, FontSize = 12, Color = theme.Text },
                RectTransform = { AnchorMin = min, AnchorMax = max },
            };
        }
        #endregion

        #region UI Callback Registry
        // Simple ephemeral callback map (UI -> chat command proxy)
        private static AdvancedHomes Instance;
        private Dictionary<string, Action> uiCallbacks = new Dictionary<string, Action>();
        private int uiCounter = 0;

        private string RegisterUiCallback(Action action)
        {
            if (Instance == null) Instance = this;
            var token = $"advhomes.cb.{++uiCounter}";
            uiCallbacks[token] = action;
            AddCovalenceCommand(token, nameof(CmdUiCallback));
            timer.Once(30f, () =>
            {
                uiCallbacks.Remove(token);
                covalence.UnregisterCommand(token);
            });
            return token;
        }

        private void CmdUiCallback(IPlayer player, string command, string[] args)
        {
            if (uiCallbacks.TryGetValue(command, out var act))
            {
                try { act.Invoke(); }
                catch (Exception e) { PrintError($"UI callback error: {e}"); }
            }
        }
        #endregion

        #region Discord Logging
        private void LogDiscord(string content)
        {
            if (!config.LogToDiscord || string.IsNullOrEmpty(config.DiscordWebhook)) return;
            var payload = JsonConvert.SerializeObject(new { content });
            webrequest.Enqueue(config.DiscordWebhook, payload, (code, resp) =>
            {
                if (code != 204 && code != 200) PrintWarning($"Discord webhook failed: {code} {resp}");
            }, this, RequestMethod.POST, new Dictionary<string, string> { ["Content-Type"] = "application/json" });
        }
        #endregion

        #region Utility
        private Theme GetTheme(string key)
        {
            if (string.IsNullOrEmpty(key) || !config.Themes.TryGetValue(key, out var t))
                return config.Themes["dark"];
            return t;
        }

        private string Lang(string key, string id = null) => lang.GetMessage(key, this, id);

        private static string ColorHex(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return "#FFFFFF";
            return hex;
        }

        private static string Escape(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            return Regex.Replace(input, "[`*_]", " ");
        }

        private static string FormatVector(Vector3 v) => $"({v.x:F1}, {v.y:F1}, {v.z:F1})";
        private static double EpochNow() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        private bool InSafeZone(Vector3 pos)
        {
            foreach (var col in UnityEngine.Object.FindObjectsOfType<TriggerSafeZone>())
            {
                var center = col.transform.position;
                if (Vector3.Distance(center, pos) <= col.size + config.SafeZoneExtraRadius)
                    return true;
            }
            return false;
        }

        private bool GroundTooHigh(Vector3 pos)
        {
            var groundY = TerrainMeta.HeightMap.GetHeight(pos);
            return (pos.y - groundY) > config.MaxSetHeightFromGround;
        }
        #endregion
    }
}
