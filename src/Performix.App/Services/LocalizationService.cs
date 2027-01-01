// WinUI 3 localization service.
//
// S1 rewrote this file: it used to read a `locale.<lang>.json` from the output directory,
// which was a *second* translation source next to the in-production UiText table
// (WINUI3-MIGRATION.md §5.4 — "必须统一：UiText 是唯一文案源"). It now resolves strings
// exactly like the WPF build: `UiText.For(language)` + English pass-through.
//
// The linked ViewModels call Translate()/Format() only, so the public surface stays
// source-compatible with PreySense.Frontend\Services\LocalizationService.cs.
//
// WinUIShellText is a small additive table for keys that only exist because the WinUI
// shell has new chrome (Home, page placeholders). UiText.cs lives in PreySense.Frontend
// and is not editable from this stage (red line: don't touch the WPF project), so the new
// keys are collected here. Every other language falls back to the English source text.

using System;
using System.Collections.Generic;
using System.Globalization;

namespace PreySense.Frontend.Services
{
    public static partial class LocalizationService
    {
        private static readonly string[] TitlePrefixes = ["Performix • ", "Performix — ", " • ", " — "];

        /// <summary>
        /// One entry of the language picker (Settings → General → Language).
        /// <paramref name="NativeName"/> is the language's own name and is never translated:
        /// a language list is the one place where the label must stay native, otherwise a user
        /// who picked the wrong language cannot find their way back.
        /// </summary>
        public sealed record LanguageOption(string Tag, string NativeName, bool HasTranslation);

        /// <summary>
        /// THE language catalogue: the single place a new language is added. A language becomes
        /// selectable by having a translation table (UiText / the TextOverrides rows below) —
        /// nothing else in the UI has to change, which is what "open for a later PR" means in
        /// practice.
        ///
        /// The five translated languages come first. 正體中文 and 日本語 are listed after them,
        /// disabled, with the reason in the row hint: the design asks for the four-language
        /// direction, but neither has a table yet, and a selectable entry that renders
        /// Simplified Chinese or English would be a fake feature (footer note in
        /// docs\design\UI-ARCH.md §4.1.5 makes the same point).
        /// </summary>
        public static IReadOnlyList<LanguageOption> LanguageOptions { get; } = new LanguageOption[]
        {
            new("zh-CN", "简体中文", true),
            new("en-US", "English", true),
            new("hi-IN", "हिन्दी", true),
            new("es-ES", "Español", true),
            new("fr-FR", "Français", true),
            new("zh-TW", "正體中文", false),
            new("ja-JP", "日本語", false),
        };

        private static readonly string[] LanguageTags =
            LanguageOptions.Select(option => option.Tag).ToArray();

        public static string CurrentLanguage { get; private set; } = "en-US";

        public static bool IsChinese => CurrentLanguage.Equals("zh-CN", StringComparison.OrdinalIgnoreCase);

        /// <summary>Every catalogue tag, in picker order (used by the tests and the picker).</summary>
        public static IReadOnlyList<string> Languages => LanguageTags;

        public static int LanguageIndex => Math.Max(0, Array.IndexOf(LanguageTags, CurrentLanguage));

        /// <summary>The catalogue entry for a tag, or null when the tag is not in the catalogue.</summary>
        public static LanguageOption? FindLanguage(string? tag) =>
            string.IsNullOrWhiteSpace(tag)
                ? null
                : LanguageOptions.FirstOrDefault(option =>
                    string.Equals(option.Tag, tag, StringComparison.OrdinalIgnoreCase));

        /// <summary>Raised after the language changed so the shell can re-apply its XAML strings.</summary>
        public static event EventHandler? LanguageChanged;

        public static string Normalize(string? language)
        {
            if (string.IsNullOrWhiteSpace(language)) return "en-US";
            // Traditional Chinese first: "zh-TW" / "zh-HK" / "zh-Hant" must not fall into the
            // Simplified branch below.
            if (language.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            {
                return language.Contains("TW", StringComparison.OrdinalIgnoreCase)
                    || language.Contains("HK", StringComparison.OrdinalIgnoreCase)
                    || language.Contains("Hant", StringComparison.OrdinalIgnoreCase)
                    || language.Contains("MO", StringComparison.OrdinalIgnoreCase)
                    ? "zh-TW"
                    : "zh-CN";
            }
            if (language.StartsWith("ja", StringComparison.OrdinalIgnoreCase)) return "ja-JP";
            if (language.StartsWith("hi", StringComparison.OrdinalIgnoreCase)) return "hi-IN";
            if (language.StartsWith("es", StringComparison.OrdinalIgnoreCase)) return "es-ES";
            if (language.StartsWith("fr", StringComparison.OrdinalIgnoreCase)) return "fr-FR";
            return "en-US";
        }

        public static void Initialize()
        {
            string saved = string.Empty;
            try { saved = PreySense.Core.Configuration.ConfigurationService.Instance.GetSnapshot().General.Language; }
            catch { /* config unavailable: fall back to the OS UI language */ }
            if (string.IsNullOrWhiteSpace(saved))
                saved = CultureInfo.CurrentUICulture.Name;
            CurrentLanguage = Normalize(saved);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(CurrentLanguage);
        }

        public static void SetLanguage(string language)
        {
            string normalized = Normalize(language);
            if (normalized == CurrentLanguage) return;
            CurrentLanguage = normalized;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(CurrentLanguage);
            LanguageChanged?.Invoke(null, EventArgs.Empty);
        }

        /// <summary>
        /// Translates an English source string. Unknown keys return the source unchanged —
        /// that is the same contract as the WPF build, so a missing row shows English
        /// instead of a raw key.
        /// </summary>
        public static string Translate(string? text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
            if (CurrentLanguage == "en-US") return text;

            if ((DirectoryStrings.TryGetValue(text, out var settingsRow) ||
                 GeneralPageStrings.TryGetValue(text, out settingsRow) ||
                 PersonalizePageStrings.TryGetValue(text, out settingsRow) ||
                 DeviceServicesStrings.TryGetValue(text, out settingsRow) ||
                 UpdatePageStrings.TryGetValue(text, out settingsRow) ||
                 AboutPageStrings.TryGetValue(text, out settingsRow) ||
                 OverlayPageStrings.TryGetValue(text, out settingsRow) ||
                 TuningPageStrings.TryGetValue(text, out settingsRow)) &&
                settingsRow.TryGetValue(CurrentLanguage, out var settingsText))
                return settingsText;

            // R3: the five performance modes are Eco / Quiet / Balanced / Performance / Beast.
            // The rows live here (all five languages) because UiText.cs is in the WPF project
            // (red line). "Turbo" is kept as a legacy alias: Core's ProfileManager still emits
            // it (SourceProfileNames) and every surface must show it as the Beast mode.
            if (TextOverrides.TryGetValue(text, out Dictionary<string, string>? overrideRow) &&
                overrideRow.TryGetValue(CurrentLanguage, out string? overrideText))
                return overrideText;

            if (UiText.For(CurrentLanguage) is { } table && table.TryGetValue(text, out string? translated))
                return translated;

            if (WinUIStrings.TryGetValue(text, out string? shellText))
                return shellText;

            foreach (string prefix in TitlePrefixes)
            {
                if (!text.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string rest = text[prefix.Length..];
                if (UiText.For(CurrentLanguage) is { } prefixTable && prefixTable.TryGetValue(rest, out string? page))
                    return prefix + page;
            }

            return text;
        }

        public static string Format(string template, params object?[] args)
        {
            try { return string.Format(CultureInfo.CurrentUICulture, Translate(template), args); }
            catch (FormatException) { return Translate(template); }
        }

        /// <summary>Convenience alias kept from the pre-S1 WinUI service.</summary>
        public static string Get(string key) => Translate(key);

        // ── R3 mode names: five languages, consulted before UiText ───────────────
        // Requirement (R3): 节能 / 静音 / 均衡 / 性能 / 狂暴 with the English source strings
        // Eco / Quiet / Balanced / Performance / Beast, and every language must have a row.
        // Quiet's zh row moves from UiText's 安静 to 静音, Turbo's from 极速 to 狂暴 (Beast).
        private static readonly Dictionary<string, Dictionary<string, string>> TextOverrides =
            new(StringComparer.Ordinal)
            {
                // CPU diagnostics and background compilation.
                ["IA and Ring cover the package. Current and cross-domain limits cover one sampled core."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "IA 和 Ring 反映整个封装的状态。电流和跨域限制只反映本次采样的核心。",
                    ["hi-IN"] = "IA और Ring पूरे पैकेज के लिए हैं। करंट और क्रॉस-डोमेन सीमाएँ केवल नमूने वाले कोर की हैं।",
                    ["es-ES"] = "IA y Ring abarcan el paquete. Los límites de corriente y entre dominios corresponden al núcleo muestreado.",
                    ["fr-FR"] = "IA et Ring concernent le processeur entier. Les limites de courant et interdomaines concernent le cœur mesuré.",
                },
                ["EDP / Other groups several constraints. It cannot identify ICCMax or PL4 on its own."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "EDP / Other 汇总了多种限制，无法单凭此项确定是 ICCMax 或 PL4。",
                    ["hi-IN"] = "EDP / Other में कई सीमाएँ शामिल हैं। केवल इससे ICCMax या PL4 की पुष्टि नहीं होती।",
                    ["es-ES"] = "EDP / Other agrupa varias restricciones. Por sí solo no identifica ICCMax ni PL4.",
                    ["fr-FR"] = "EDP / Other regroupe plusieurs contraintes et ne suffit pas à identifier ICCMax ou PL4.",
                },
                ["Voltage offsets · Core / Cache"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "电压偏移 · 核心 / 缓存",
                    ["hi-IN"] = "वोल्टेज ऑफ़सेट · कोर / कैश",
                    ["es-ES"] = "Ajustes de voltaje · Núcleo / Caché",
                    ["fr-FR"] = "Décalages de tension · Cœur / Cache",
                },
                ["HWiNFO reads offsets at startup. Later changes may be missing. A dash means unknown."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "HWiNFO 在启动时读取偏移，之后的改动可能不会显示。破折号表示未知。",
                    ["hi-IN"] = "HWiNFO शुरू होते समय ऑफ़सेट पढ़ता है। बाद के बदलाव शायद न दिखें। डैश का अर्थ अज्ञात है।",
                    ["es-ES"] = "HWiNFO lee los ajustes al iniciarse. Los cambios posteriores pueden no aparecer. Un guion indica un valor desconocido.",
                    ["fr-FR"] = "HWiNFO lit les décalages au démarrage. Les changements ultérieurs peuvent manquer. Un tiret indique une valeur inconnue.",
                },
                ["IA VR thermal alert"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "IA 供电过热告警",
                    ["hi-IN"] = "IA VR ताप चेतावनी",
                    ["es-ES"] = "Alerta térmica VR de IA",
                    ["fr-FR"] = "Alerte thermique VR IA",
                },
                ["Ring VR thermal alert"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "Ring 供电过热告警",
                    ["hi-IN"] = "Ring VR ताप चेतावनी",
                    ["es-ES"] = "Alerta térmica VR de Ring",
                    ["fr-FR"] = "Alerte thermique VR Ring",
                },
                ["Core current limit"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "核心电流限制",
                    ["hi-IN"] = "कोर करंट सीमा",
                    ["es-ES"] = "Límite de corriente del núcleo",
                    ["fr-FR"] = "Limite de courant du cœur",
                },
                ["Cross-domain limit"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "跨域限制",
                    ["hi-IN"] = "क्रॉस-डोमेन सीमा",
                    ["es-ES"] = "Límite entre dominios",
                    ["fr-FR"] = "Limite interdomaines",
                },
                ["Sampled logical processor · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "采样逻辑处理器 · {0}",
                    ["hi-IN"] = "नमूने का लॉजिकल प्रोसेसर · {0}",
                    ["es-ES"] = "Procesador lógico muestreado · {0}",
                    ["fr-FR"] = "Processeur logique mesuré · {0}",
                },
                ["VR configuration lock · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "VR 配置锁 · {0}",
                    ["hi-IN"] = "VR कॉन्फ़िगरेशन लॉक · {0}",
                    ["es-ES"] = "Bloqueo de configuración VR · {0}",
                    ["fr-FR"] = "Verrou de configuration VR · {0}",
                },
                ["HWiNFO at startup · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "HWiNFO 启动时读数 · {0}",
                    ["hi-IN"] = "HWiNFO शुरू होने पर · {0}",
                    ["es-ES"] = "Al iniciar HWiNFO · {0}",
                    ["fr-FR"] = "Au démarrage de HWiNFO · {0}",
                },
                ["ThrottleStop profile 1 · saved · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "ThrottleStop 档案 1 已保存 · {0}",
                    ["hi-IN"] = "ThrottleStop प्रोफ़ाइल 1 · सहेजा गया · {0}",
                    ["es-ES"] = "ThrottleStop perfil 1 · guardado · {0}",
                    ["fr-FR"] = "ThrottleStop profil 1 · enregistré · {0}",
                },
                ["XTU boot log · {0} · {1}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "XTU 历史启动记录 · {0} · {1}",
                    ["hi-IN"] = "XTU बूट लॉग · {0} · {1}",
                    ["es-ES"] = "Registro de arranque XTU · {0} · {1}",
                    ["fr-FR"] = "Journal de démarrage XTU · {0} · {1}",
                },
                ["XTU reported a VBS compatibility restriction on this boot."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "本次启动时，XTU 报告受到基于虚拟化的安全性（VBS）兼容性限制。",
                    ["hi-IN"] = "इस बूट पर XTU ने VBS संगतता प्रतिबंध की सूचना दी।",
                    ["es-ES"] = "XTU indicó una restricción de compatibilidad con VBS en este arranque.",
                    ["fr-FR"] = "XTU a signalé une restriction de compatibilité VBS à ce démarrage.",
                },
                ["Enabled"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "已启用",
                    ["hi-IN"] = "सक्षम",
                    ["es-ES"] = "Habilitado",
                    ["fr-FR"] = "Activé",
                },
                ["CPU details and history"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "CPU 详情与历史记录",
                    ["hi-IN"] = "CPU विवरण और इतिहास",
                    ["es-ES"] = "Detalles e historial de la CPU",
                    ["fr-FR"] = "Détails et historique du CPU",
                },
                ["Compiler workers"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "编译工作进程",
                    ["hi-IN"] = "कंपाइलर प्रक्रियाएँ",
                    ["es-ES"] = "Procesos de compilación",
                    ["fr-FR"] = "Processus de compilation",
                },
                ["Could not restore {0} workers. Performix will retry."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "有 {0} 个进程暂时无法恢复，Performix 将自动重试。",
                    ["hi-IN"] = "{0} प्रक्रियाओं की प्राथमिकता बहाल नहीं हो सकी। Performix फिर से कोशिश करेगा।",
                    ["es-ES"] = "No se pudo restaurar la prioridad de {0} procesos. Performix volverá a intentarlo.",
                    ["fr-FR"] = "Impossible de rétablir la priorité de {0} processus. Performix réessaiera.",
                },
                ["CPU busy"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "CPU 忙碌时间占比",
                    ["hi-IN"] = "CPU का व्यस्त समय",
                    ["es-ES"] = "Ocupación de la CPU",
                    ["fr-FR"] = "Occupation CPU",
                },
                ["Limit readings are incomplete or unavailable."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "限制标志读取不全或不可用。",
                    ["hi-IN"] = "सीमा की रीडिंग अधूरी हैं या उपलब्ध नहीं हैं।",
                    ["es-ES"] = "Las lecturas de los límites están incompletas o no están disponibles.",
                    ["fr-FR"] = "Les données sur les limites sont incomplètes ou indisponibles.",
                },
                ["ThrottleStop process · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "ThrottleStop 进程 · {0}",
                    ["hi-IN"] = "ThrottleStop प्रक्रिया · {0}",
                    ["es-ES"] = "Proceso de ThrottleStop · {0}",
                    ["fr-FR"] = "Processus ThrottleStop · {0}",
                },
                ["Could not read the active CPU power settings."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "无法读取当前电源计划的 CPU 设置。",
                    ["hi-IN"] = "मौजूदा पावर प्लान की CPU सेटिंग नहीं पढ़ी जा सकी।",
                    ["es-ES"] = "No se pudo leer la configuración de CPU del plan de energía activo.",
                    ["fr-FR"] = "Impossible de lire les paramètres du processeur du mode d’alimentation actif.",
                },
                ["Busy clock (APERF/MPERF) · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "忙时频率（APERF/MPERF）· {0}",
                    ["hi-IN"] = "सक्रिय आवृत्ति (APERF/MPERF) · {0}",
                    ["es-ES"] = "Frecuencia en actividad (APERF/MPERF) · {0}",
                    ["fr-FR"] = "Fréquence en activité (APERF/MPERF) · {0}",
                },
                ["C0 residency · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "C0 驻留时间占比 · {0}",
                    ["hi-IN"] = "C0 में बिताया गया समय · {0}",
                    ["es-ES"] = "Tiempo en C0 · {0}",
                    ["fr-FR"] = "Temps passé en C0 · {0}",
                },
                ["Stop sampling"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "停止采样",
                    ["hi-IN"] = "नमूने लेना रोकें",
                    ["es-ES"] = "Detener muestreo",
                    ["fr-FR"] = "Arrêter",
                },
                ["XTU process · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "XTU 进程 · {0}",
                    ["hi-IN"] = "XTU प्रक्रिया · {0}",
                    ["es-ES"] = "Proceso de XTU · {0}",
                    ["fr-FR"] = "Processus XTU · {0}",
                },
                ["Logical processor data unavailable."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "逻辑处理器数据不可用。",
                    ["hi-IN"] = "लॉजिकल प्रोसेसर का डेटा उपलब्ध नहीं है।",
                    ["es-ES"] = "No hay datos de los procesadores lógicos.",
                    ["fr-FR"] = "Données des processeurs logiques indisponibles.",
                },
                ["Processor · Busy · Windows estimate"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "处理器 · 忙碌占比 · Windows 估算频率",
                    ["hi-IN"] = "प्रोसेसर · व्यस्त समय · Windows का फ़्रीक्वेंसी अनुमान",
                    ["es-ES"] = "Procesador · Ocupación · Frecuencia estimada por Windows",
                    ["fr-FR"] = "Processeur · Occupation · Fréquence estimée par Windows",
                },
                ["Read-only"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "只读",
                    ["hi-IN"] = "केवल पढ़ने के लिए",
                    ["es-ES"] = "Solo lectura",
                    ["fr-FR"] = "Lecture seule",
                },
                ["Reported power is unusually low for this load. It cannot rule out a power limit."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "当前负载下的功耗读数异常偏低，不能据此排除功耗限制。",
                    ["hi-IN"] = "इस लोड के लिए दर्ज बिजली खपत असामान्य रूप से कम है। इससे पावर सीमा की संभावना खारिज नहीं होती।",
                    ["es-ES"] = "La lectura de potencia es inusualmente baja para esta carga. No se puede descartar un límite de potencia.",
                    ["fr-FR"] = "La puissance indiquée est anormalement faible pour cette charge. Une limite de puissance reste possible.",
                },
                ["Adjusted {0} · restored {1}. Exited or externally changed workers are skipped."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "已调整 {0} 个，已恢复 {1} 个。已退出或被其他程序改动的进程会跳过。",
                    ["hi-IN"] = "{0} में बदलाव किया · {1} बहाल की गईं। बंद हो चुकी या किसी और के द्वारा बदली गई प्रक्रियाएँ छोड़ दी जाती हैं।",
                    ["es-ES"] = "Procesos ajustados · {0} · Restaurados · {1}. Se omiten los que han finalizado o cuya prioridad se ha modificado externamente.",
                    ["fr-FR"] = "Priorités modifiées · {0} · Rétablies · {1}. Les processus terminés ou modifiés par un autre programme sont ignorés.",
                },
                ["Running XTU service · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "运行中的 XTU 服务 · {0}",
                    ["hi-IN"] = "चल रही XTU सेवा · {0}",
                    ["es-ES"] = "Servicio de XTU en ejecución · {0}",
                    ["fr-FR"] = "Service XTU en cours d’exécution · {0}",
                },
                ["Sampling every 2 seconds. Auto-hide is paused."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "每 2 秒采样一次，已暂停失焦自动隐藏。",
                    ["hi-IN"] = "हर 2 सेकंड में नमूना लिया जा रहा है। अपने आप छिपना रुका हुआ है।",
                    ["es-ES"] = "Muestreo cada 2 segundos. Ocultación automática en pausa.",
                    ["fr-FR"] = "Mesure toutes les 2 secondes. Masquage automatique suspendu.",
                },
                ["Session ended"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "本次调整已结束",
                    ["hi-IN"] = "सत्र समाप्त हुआ",
                    ["es-ES"] = "Sesión finalizada",
                    ["fr-FR"] = "Session terminée",
                },
                ["{0} · CPU busy {1} · Windows estimate {2}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "{0} · CPU 忙碌时间占比 {1} · Windows 估算频率 {2}",
                    ["hi-IN"] = "{0} · CPU का व्यस्त समय {1} · Windows का फ़्रीक्वेंसी अनुमान {2}",
                    ["es-ES"] = "{0} · Ocupación de la CPU {1} · Frecuencia estimada por Windows {2}",
                    ["fr-FR"] = "{0} · Occupation CPU {1} · Fréquence estimée par Windows {2}",
                },
                ["{0} left · {1} workers at lower priority"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "剩余 {0} · 已降低 {1} 个进程的优先级",
                    ["hi-IN"] = "{0} शेष · {1} प्रक्रियाओं की प्राथमिकता कम है",
                    ["es-ES"] = "Tiempo restante · {0} · Procesos con prioridad reducida · {1}",
                    ["fr-FR"] = "Temps restant {0} · {1} processus à priorité réduite",
                },
                ["Not detected"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "未检测到",
                    ["hi-IN"] = "पता नहीं चला",
                    ["es-ES"] = "No detectado",
                    ["fr-FR"] = "Non détecté",
                },
                ["CPU"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "CPU",
                    ["hi-IN"] = "CPU",
                    ["es-ES"] = "CPU",
                    ["fr-FR"] = "CPU",
                },
                ["MSR readings are unsupported on this CPU."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "此 CPU 不支持当前的 MSR 读取方式。",
                    ["hi-IN"] = "यह CPU इस तरीके से MSR पढ़ने का समर्थन नहीं करता।",
                    ["es-ES"] = "Este método de lectura de MSR no es compatible con esta CPU.",
                    ["fr-FR"] = "La lecture des registres MSR n’est pas prise en charge sur ce CPU.",
                },
                ["Start sampling"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "开始采样",
                    ["hi-IN"] = "नमूने लेना शुरू करें",
                    ["es-ES"] = "Iniciar muestreo",
                    ["fr-FR"] = "Mesurer",
                },
                ["Choose a file with the .csv extension."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "请选择扩展名为 .csv 的文件。",
                    ["hi-IN"] = ".csv एक्सटेंशन वाली फ़ाइल चुनें।",
                    ["es-ES"] = "Elige un archivo con la extensión .csv.",
                    ["fr-FR"] = "Choisissez un fichier portant l’extension .csv.",
                },
                ["Retry restore"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "重新尝试恢复",
                    ["hi-IN"] = "बहाल करने की फिर से कोशिश करें",
                    ["es-ES"] = "Reintentar restauración",
                    ["fr-FR"] = "Réessayer la restauration",
                },
                ["Sampling failed. Try again."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "采样失败，请重试。",
                    ["hi-IN"] = "नमूना नहीं लिया जा सका। फिर से कोशिश करें।",
                    ["es-ES"] = "Error de muestreo. Vuelve a intentarlo.",
                    ["fr-FR"] = "Échec de la mesure. Réessayez.",
                },
                ["Memory modules · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "内存条数量 · {0}",
                    ["hi-IN"] = "मेमोरी मॉड्यूल · {0}",
                    ["es-ES"] = "Módulos de memoria · {0}",
                    ["fr-FR"] = "Barrettes mémoire · {0}",
                },
                ["Stop and restore priority"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "停止并恢复优先级",
                    ["hi-IN"] = "रोकें और प्राथमिकता बहाल करें",
                    ["es-ES"] = "Detener y restaurar la prioridad",
                    ["fr-FR"] = "Arrêter et rétablir la priorité",
                },
                ["IA EDP at ≥90% CPU busy · {0}/{1} samples"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "CPU 忙碌占比 ≥90% 时触发 IA EDP · {0}/{1} 次",
                    ["hi-IN"] = "CPU ≥90% व्यस्त होने पर IA EDP · {0}/{1} नमूने",
                    ["es-ES"] = "IA EDP con CPU ocupada ≥90% · {0}/{1} muestras",
                    ["fr-FR"] = "IA EDP à ≥90 % d’occupation CPU · {0}/{1} mesures",
                },
                ["IA EDP below 90% CPU busy · {0}/{1} samples"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "CPU 忙碌占比低于 90% 时触发 IA EDP · {0}/{1} 次",
                    ["hi-IN"] = "CPU 90% से कम व्यस्त होने पर IA EDP · {0}/{1} नमूने",
                    ["es-ES"] = "IA EDP con CPU ocupada por debajo del 90% · {0}/{1} muestras",
                    ["fr-FR"] = "IA EDP sous 90 % d’occupation CPU · {0}/{1} mesures",
                },
                ["At ≥90% busy with IA EDP, sampled core current limit · {0}/{1}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "在忙碌占比 ≥90% 且触发 IA EDP 的样本中，采样核心同时报告电流限制 · {0}/{1} 次",
                    ["hi-IN"] = "CPU ≥90% व्यस्त और IA EDP सक्रिय होने पर जाँचे गए कोर की करंट सीमा · {0}/{1}",
                    ["es-ES"] = "Con uso ≥90% e IA EDP, límite de corriente en el núcleo muestreado · {0}/{1}",
                    ["fr-FR"] = "À ≥90 % avec IA EDP, limite de courant du cœur mesuré · {0}/{1}",
                },
                ["MSR readings unavailable."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "MSR 读数不可用。",
                    ["hi-IN"] = "MSR रीडिंग उपलब्ध नहीं हैं।",
                    ["es-ES"] = "Las lecturas de MSR no están disponibles.",
                    ["fr-FR"] = "Relevés MSR indisponibles.",
                },
                ["Some MSR readings are unavailable."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "部分 MSR 读数不可用。",
                    ["hi-IN"] = "कुछ MSR रीडिंग उपलब्ध नहीं हैं।",
                    ["es-ES"] = "Algunas lecturas de MSR no están disponibles.",
                    ["fr-FR"] = "Certains relevés MSR sont indisponibles.",
                },
                ["Detected"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "已检测到",
                    ["hi-IN"] = "पता चला",
                    ["es-ES"] = "Detectado",
                    ["fr-FR"] = "Détecté",
                },
                ["Only your Normal priority workers are changed. Stop, expiry or normal app exit restores them."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "仅调整当前账户下优先级为正常的工作进程。停止、到期或正常退出应用时自动恢复。",
                    ["hi-IN"] = "केवल आपके खाते की सामान्य प्राथमिकता वाली प्रक्रियाएँ बदली जाती हैं। सत्र रोकने, समय पूरा होने या ऐप सामान्य रूप से बंद होने पर प्राथमिकता बहाल हो जाती है।",
                    ["es-ES"] = "Solo se ajustan tus procesos con prioridad normal. La prioridad se restaura al detener el ajuste, al finalizar el plazo o al cerrar la aplicación con normalidad.",
                    ["fr-FR"] = "Seuls vos processus de priorité normale sont concernés. La priorité est rétablie à l’arrêt de la session, à son expiration ou à la fermeture normale de l’application.",
                },
                ["Installed memory · {0} GiB"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "已安装内存 · {0} GiB",
                    ["hi-IN"] = "इंस्टॉल की गई मेमोरी · {0} GiB",
                    ["es-ES"] = "Memoria instalada · {0} GiB",
                    ["fr-FR"] = "Mémoire installée · {0} Gio",
                },
                ["MSR driver unavailable."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "MSR 驱动不可用。",
                    ["hi-IN"] = "MSR ड्राइवर उपलब्ध नहीं है।",
                    ["es-ES"] = "El controlador de MSR no está disponible.",
                    ["fr-FR"] = "Pilote MSR indisponible.",
                },
                ["ThrottleStop configuration · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "ThrottleStop 配置文件 · {0}",
                    ["hi-IN"] = "ThrottleStop कॉन्फ़िगरेशन · {0}",
                    ["es-ES"] = "Configuración de ThrottleStop · {0}",
                    ["fr-FR"] = "Configuration de ThrottleStop · {0}",
                },
                ["Thermal"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "温度限制",
                    ["hi-IN"] = "तापमान सीमा",
                    ["es-ES"] = "Límite térmico",
                    ["fr-FR"] = "Limite thermique",
                },
                ["ThrottleStop startup task · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "ThrottleStop 启动任务 · {0}",
                    ["hi-IN"] = "ThrottleStop स्टार्टअप कार्य · {0}",
                    ["es-ES"] = "Tarea de inicio de ThrottleStop · {0}",
                    ["fr-FR"] = "Tâche de démarrage de ThrottleStop · {0}",
                },
                ["Give other apps more CPU time by lowering the priority of existing and new background compiler workers for 10 minutes. Builds may take longer."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "将所选编译器当前和新启动的后台工作进程设为低于正常优先级，持续 10 分钟，为其他应用留出 CPU 时间。编译可能需要更久。",
                    ["hi-IN"] = "दूसरे ऐप को CPU का अधिक समय देने के लिए बैकग्राउंड में चल रही और नई कंपाइलर प्रक्रियाओं की प्राथमिकता 10 मिनट के लिए कम करें। बिल्ड में अधिक समय लग सकता है।",
                    ["es-ES"] = "Durante 10 minutos, se reduce la prioridad de los procesos de compilación en segundo plano, tanto actuales como nuevos, para que las demás aplicaciones dispongan de más tiempo de CPU. La compilación puede tardar más.",
                    ["fr-FR"] = "Pendant 10 minutes, la priorité des processus de compilation en arrière-plan, actuels et nouveaux, est réduite pour laisser plus de temps CPU aux autres applications. La compilation peut prendre plus de temps.",
                },
                ["These legacy controls require the bundled kernel driver."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "此处的旧版调校控件需要内置内核驱动。",
                    ["hi-IN"] = "इन पुराने नियंत्रणों के लिए साथ दिया गया कर्नेल ड्राइवर चाहिए।",
                    ["es-ES"] = "Los controles anteriores requieren el controlador de kernel incluido.",
                    ["fr-FR"] = "Les anciens contrôles nécessitent le pilote de noyau fourni.",
                },
                ["Settings are saved for this mode. Apply again each time Performix starts."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "参数按档位保存，调校仅在本次运行中启用。重启 Performix 后需手动应用。",
                    ["hi-IN"] = "सेटिंग इस मोड में सहेजी जाती हैं। हर बार Performix शुरू होने पर फिर से लागू करें।",
                    ["es-ES"] = "Los ajustes se guardan para este modo. Vuelve a aplicarlos cada vez que inicies Performix.",
                    ["fr-FR"] = "Les réglages sont enregistrés pour ce mode. Réappliquez-les à chaque démarrage de Performix.",
                },
                ["Read Intel XTU and hardware ratios"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "读取 XTU 参数和硬件倍频表",
                    ["hi-IN"] = "Intel XTU और हार्डवेयर गुणक पढ़ें",
                    ["es-ES"] = "Leer Intel XTU y multiplicadores de hardware",
                    ["fr-FR"] = "Lire Intel XTU et les ratios matériels"
                },
                ["CPU power and undervolting"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "CPU 功耗与降压",
                    ["hi-IN"] = "CPU पावर और अंडरवोल्टिंग",
                    ["es-ES"] = "Potencia y reducción de voltaje de CPU",
                    ["fr-FR"] = "Puissance et sous-tension CPU",
                },
                ["Long power limit (W) · PL1"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "长时功耗 (W) · PL1",
                    ["hi-IN"] = "दीर्घकालिक सीमा (W) · PL1",
                    ["es-ES"] = "Límite sostenido (W) · PL1",
                    ["fr-FR"] = "Limite continue (W) · PL1",
                },
                ["Short power limit (W) · PL2"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "短时功耗 (W) · PL2",
                    ["hi-IN"] = "अल्पकालिक सीमा (W) · PL2",
                    ["es-ES"] = "Límite breve (W) · PL2",
                    ["fr-FR"] = "Limite courte (W) · PL2",
                },
                ["Turbo ratio (1–8 cores)"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "睿频倍频（1～8 核）",
                    ["hi-IN"] = "टर्बो गुणक (1–8 कोर)",
                    ["es-ES"] = "Multiplicador turbo (1–8 núcleos)",
                    ["fr-FR"] = "Ratio turbo (1–8 cœurs)",
                },
                ["CPU core offset (mV)"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "CPU 核心偏移 (mV)",
                    ["hi-IN"] = "CPU कोर ऑफ़सेट (mV)",
                    ["es-ES"] = "Ajuste de núcleo (mV)",
                    ["fr-FR"] = "Décalage cœur CPU (mV)",
                },
                ["CPU cache offset (mV)"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "CPU 缓存偏移 (mV)",
                    ["hi-IN"] = "CPU कैश ऑफ़सेट (mV)",
                    ["es-ES"] = "Ajuste de caché (mV)",
                    ["fr-FR"] = "Décalage cache CPU (mV)",
                },
                ["Intel GPU offset (mV)"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "Intel 核显偏移 (mV)",
                    ["hi-IN"] = "Intel GPU ऑफ़सेट (mV)",
                    ["es-ES"] = "Ajuste de GPU Intel (mV)",
                    ["fr-FR"] = "Décalage GPU Intel (mV)",
                },
                ["Connect AC power and close ThrottleStop and XTU. Undervolting can cause crashes. Save your work before applying."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "请接通电源，退出 ThrottleStop 和 XTU。降压可能导致死机，请先保存工作。",
                    ["hi-IN"] = "चार्जर लगाएँ और ThrottleStop व XTU बंद करें। वोल्टेज कम करने से सिस्टम क्रैश हो सकता है। पहले काम सहेजें।",
                    ["es-ES"] = "Conecta el equipo a la corriente y cierra ThrottleStop y XTU. Guarda el trabajo antes de bajar el voltaje, ya que el sistema podría bloquearse.",
                    ["fr-FR"] = "Branchez le PC et fermez ThrottleStop et XTU. Sauvegardez votre travail avant de réduire la tension, car cela peut provoquer un plantage.",
                },
                ["Save and apply"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "保存并应用",
                    ["hi-IN"] = "सहेजें और लागू करें",
                    ["es-ES"] = "Guardar y aplicar",
                    ["fr-FR"] = "Enregistrer et appliquer",
                },
                ["Stop and restore"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "停用并恢复",
                    ["hi-IN"] = "रोकें और बहाल करें",
                    ["es-ES"] = "Parar y restaurar",
                    ["fr-FR"] = "Arrêter et rétablir",
                },
                ["Select Performance or Beast to edit CPU tuning."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "切换到性能或狂暴档后可编辑 CPU 参数。",
                    ["hi-IN"] = "CPU बदलने के लिए प्रदर्शन या बीस्ट चुनें।",
                    ["es-ES"] = "Elige Rendimiento o Bestia para ajustar la CPU.",
                    ["fr-FR"] = "Choisissez Performance ou Bête pour régler le CPU.",
                },
                ["Use whole watts from 15 to 115, PL1 ≤ PL2, a whole ratio from 25 to 46 and offsets from −79.1015625 to 0 mV."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "功耗请填 15～115 W 的整数，且 PL1 不高于 PL2。倍频限 25～46 的整数，电压偏移限 −79.1015625～0 mV。",
                    ["hi-IN"] = "पावर 15–115 W और गुणक 25–46 के पूर्णांक हों। PL1 ≤ PL2 और ऑफ़सेट −79.1015625 से 0 mV तक रखें।",
                    ["es-ES"] = "Usa enteros de 15 a 115 W, PL1 ≤ PL2, multiplicador entero de 25 a 46 y ajustes de −79,1015625 a 0 mV.",
                    ["fr-FR"] = "Utilisez des entiers de 15 à 115 W, PL1 ≤ PL2, un ratio entier de 25 à 46 et des décalages de −79,1015625 à 0 mV.",
                },
                ["Core / Cache / Intel GPU (mV) · {0} / {1} / {2}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "核心 / 缓存 / 核显 (mV) · {0} / {1} / {2}",
                    ["hi-IN"] = "कोर / कैश / Intel GPU (mV) · {0} / {1} / {2}",
                    ["es-ES"] = "Núcleo / caché / GPU Intel (mV) · {0} / {1} / {2}",
                    ["fr-FR"] = "Cœur / cache / GPU Intel (mV) · {0} / {1} / {2}",
                },
                ["Performix will write and verify these settings. This mode will use them on AC power. Undervolting can cause crashes."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "Performix 将写入并回读验证，接电时此档将使用这组设置。降压可能导致死机。",
                    ["hi-IN"] = "Performix सेटिंग लिखकर जाँचेगा। चार्जर लगने पर इस मोड में ये लागू होंगी। वोल्टेज घटाने से सिस्टम क्रैश हो सकता है।",
                    ["es-ES"] = "Performix escribirá y verificará los ajustes de este modo para corriente alterna. Bajar el voltaje puede bloquear el equipo.",
                    ["fr-FR"] = "Performix appliquera et vérifiera ces réglages pour ce mode sur secteur. La sous-tension peut provoquer un plantage.",
                },
                ["This build cannot write CPU voltage or hardware power limits."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "此版本无法写入 CPU 电压或硬件功耗限制。",
                    ["hi-IN"] = "यह बिल्ड CPU वोल्टेज या हार्डवेयर की पावर सीमाएँ नहीं बदल सकता।",
                    ["es-ES"] = "Esta versión no puede modificar el voltaje de la CPU ni los límites de potencia del hardware.",
                    ["fr-FR"] = "Cette version ne peut modifier ni la tension du CPU ni les limites de puissance matérielles.",
                },
                ["Some workers could not be checked or adjusted. Performix will retry."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "部分编译进程暂时无法检测或调整，Performix 将自动重试。",
                    ["hi-IN"] = "कुछ प्रक्रियाओं की जाँच या उनमें बदलाव नहीं हो सका। Performix फिर से कोशिश करेगा।",
                    ["es-ES"] = "No se pudieron comprobar o ajustar algunos procesos. Performix volverá a intentarlo.",
                    ["fr-FR"] = "Impossible de vérifier ou de modifier certains processus. Performix réessaiera.",
                },
                ["Active indicators · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "当前触发的标志 · {0}",
                    ["hi-IN"] = "सक्रिय संकेतक · {0}",
                    ["es-ES"] = "Indicadores activos · {0}",
                    ["fr-FR"] = "Indicateurs actifs · {0}",
                },
                ["Windows utility · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "Windows 处理器效用 · {0}",
                    ["hi-IN"] = "Windows प्रोसेसर उपयोगिता · {0}",
                    ["es-ES"] = "Utilidad del procesador según Windows · {0}",
                    ["fr-FR"] = "Utilisation pondérée par Windows · {0}",
                },
                ["Export CPU samples"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "导出 CPU 采样记录",
                    ["hi-IN"] = "CPU के नमूने निर्यात करें",
                    ["es-ES"] = "Exportar muestras de la CPU",
                    ["fr-FR"] = "Exporter les mesures du CPU",
                },
                ["MSR readings available"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "MSR 读数可用",
                    ["hi-IN"] = "MSR रीडिंग उपलब्ध हैं",
                    ["es-ES"] = "Lecturas de MSR disponibles",
                    ["fr-FR"] = "Relevés MSR disponibles",
                },
                ["Active"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "已触发",
                    ["hi-IN"] = "सक्रिय",
                    ["es-ES"] = "Activo",
                    ["fr-FR"] = "Actif",
                },
                ["Max turbo ratio"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "最高睿频倍频",
                    ["hi-IN"] = "अधिकतम टर्बो गुणक",
                    ["es-ES"] = "Multiplicador turbo máximo",
                    ["fr-FR"] = "Multiplicateur turbo maximal",
                },
                ["Restoring compiler priority"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "正在恢复编译器优先级",
                    ["hi-IN"] = "कंपाइलर की प्राथमिकता बहाल की जा रही है",
                    ["es-ES"] = "Restaurando la prioridad del compilador",
                    ["fr-FR"] = "Rétablissement de la priorité du compilateur",
                },
                ["{0} · {1} of 120 samples retained"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "{0} · 已保留 {1} / 120 条记录",
                    ["hi-IN"] = "{0} · 120 में से {1} नमूने रखे गए",
                    ["es-ES"] = "{0} · {1} de 120 muestras conservadas",
                    ["fr-FR"] = "{0} · {1} mesures conservées sur 120",
                },
                ["Lower priority for 10 minutes"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "降低优先级 10 分钟",
                    ["hi-IN"] = "10 मिनट के लिए प्राथमिकता घटाएँ",
                    ["es-ES"] = "Reducir la prioridad durante 10 minutos",
                    ["fr-FR"] = "Réduire la priorité pendant 10 min",
                },
                ["CPU diagnostics"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "CPU 诊断",
                    ["hi-IN"] = "CPU जाँच",
                    ["es-ES"] = "Diagnóstico de la CPU",
                    ["fr-FR"] = "Diagnostic du CPU",
                },
                ["Package power · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "CPU 封装功耗 · {0}",
                    ["hi-IN"] = "CPU पैकेज की बिजली खपत · {0}",
                    ["es-ES"] = "Potencia del encapsulado · {0}",
                    ["fr-FR"] = "Puissance du processeur (package) · {0}",
                },
                ["Saved voltage settings · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "已保存的电压设置 · {0}",
                    ["hi-IN"] = "सहेजी गई वोल्टेज सेटिंग · {0}",
                    ["es-ES"] = "Ajustes de voltaje guardados · {0}",
                    ["fr-FR"] = "Réglages de tension enregistrés · {0}",
                },
                ["Hardware limits"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "硬件限制",
                    ["hi-IN"] = "हार्डवेयर की सीमाएँ",
                    ["es-ES"] = "Límites de hardware",
                    ["fr-FR"] = "Limites matérielles",
                },
                ["No limit indicators active in this sample."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "本次采样未发现限制标志触发。",
                    ["hi-IN"] = "इस नमूने में कोई सीमा संकेतक सक्रिय नहीं है।",
                    ["es-ES"] = "Ningún indicador de límite está activo en esta muestra.",
                    ["fr-FR"] = "Aucun indicateur de limite actif pour cette mesure.",
                },
                ["Ring EDP"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "环形总线 EDP",
                    ["hi-IN"] = "रिंग EDP",
                    ["es-ES"] = "EDP del bus de anillo",
                    ["fr-FR"] = "EDP de l’anneau",
                },
                ["IA EDP / Other history"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "IA EDP / Other 历史",
                    ["hi-IN"] = "IA EDP / Other इतिहास",
                    ["es-ES"] = "Historial IA EDP / Other",
                    ["fr-FR"] = "Historique IA EDP / Other"
                },
                ["Ring EDP history"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "环形总线 EDP 历史",
                    ["hi-IN"] = "Ring EDP इतिहास",
                    ["es-ES"] = "Historial EDP del bus de anillo",
                    ["fr-FR"] = "Historique EDP de l’anneau"
                },
                ["Check CPU load and limits. Closing this page clears the samples."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "查看 CPU 负载和限制。离开本页后将清空采样记录。",
                    ["hi-IN"] = "CPU लोड और सीमाएँ जाँचें। पेज बंद करने पर सभी नमूने मिट जाएँगे।",
                    ["es-ES"] = "Consulta la carga y los límites de la CPU. Al cerrar esta página se borran las muestras.",
                    ["fr-FR"] = "Consultez la charge et les limites du CPU. Fermer cette page efface les mesures.",
                },
                ["Inactive"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "未触发",
                    ["hi-IN"] = "निष्क्रिय",
                    ["es-ES"] = "Inactivo",
                    ["fr-FR"] = "Inactif",
                },
                ["Export CSV"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "导出 CSV",
                    ["hi-IN"] = "CSV निर्यात करें",
                    ["es-ES"] = "Exportar CSV",
                    ["fr-FR"] = "Exporter en CSV",
                },
                ["These settings control Windows CPU scheduling. They do not apply ThrottleStop voltage or power settings."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "这些选项控制 Windows CPU 调度，不会应用 ThrottleStop 中的电压或功耗设置。",
                    ["hi-IN"] = "ये सेटिंग Windows में CPU शेड्यूलिंग नियंत्रित करती हैं। ये ThrottleStop की वोल्टेज या पावर सेटिंग लागू नहीं करतीं।",
                    ["es-ES"] = "Estos ajustes controlan cómo asigna Windows el tiempo de CPU. No aplican los ajustes de voltaje ni de potencia de ThrottleStop.",
                    ["fr-FR"] = "Ces réglages contrôlent l’ordonnancement du CPU sous Windows. Ils n’appliquent pas les réglages de tension ou de puissance de ThrottleStop.",
                },
                ["Background compilation"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "后台编译",
                    ["hi-IN"] = "बैकग्राउंड में कंपाइलेशन",
                    ["es-ES"] = "Compilación en segundo plano",
                    ["fr-FR"] = "Compilation en arrière-plan",
                },
                ["Windows estimate"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "Windows 估算频率",
                    ["hi-IN"] = "Windows का फ़्रीक्वेंसी अनुमान",
                    ["es-ES"] = "Frecuencia estimada por Windows",
                    ["fr-FR"] = "Estimation Windows",
                },
                ["MSR access denied."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "无权读取 MSR。",
                    ["hi-IN"] = "MSR पढ़ने की अनुमति नहीं है।",
                    ["es-ES"] = "Acceso denegado a los MSR.",
                    ["fr-FR"] = "Accès aux registres MSR refusé.",
                },
                ["Could not export samples. Try another location."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "导出失败，请尝试其他保存位置。",
                    ["hi-IN"] = "नमूने निर्यात नहीं हो सके। कोई दूसरी जगह चुनें।",
                    ["es-ES"] = "No se pudieron exportar las muestras. Prueba con otra ubicación.",
                    ["fr-FR"] = "Échec de l’exportation. Essayez un autre emplacement.",
                },
                ["Saved power settings · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "已保存的功耗设置 · {0}",
                    ["hi-IN"] = "सहेजी गई पावर सेटिंग · {0}",
                    ["es-ES"] = "Ajustes de potencia guardados · {0}",
                    ["fr-FR"] = "Réglages de puissance enregistrés · {0}",
                },
                ["Waiting for background workers at Normal priority."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "正在等待优先级为正常的后台编译进程。",
                    ["hi-IN"] = "सामान्य प्राथमिकता वाली बैकग्राउंड प्रक्रियाओं की प्रतीक्षा है।",
                    ["es-ES"] = "Esperando procesos en segundo plano con prioridad normal.",
                    ["fr-FR"] = "En attente de processus en arrière-plan de priorité normale.",
                },
                ["Recent samples"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "最近采样",
                    ["hi-IN"] = "हाल के नमूने",
                    ["es-ES"] = "Muestras recientes",
                    ["fr-FR"] = "Mesures récentes",
                },
                ["Saved settings do not show what is active. This panel cannot write FIVR voltage or PL1/PL2 limits."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "已保存的设置不代表当前生效值。此面板不写入 FIVR 电压或 PL1/PL2 功耗限制。",
                    ["hi-IN"] = "सहेजी गई सेटिंग से यह पता नहीं चलता कि अभी क्या लागू है। यह पैनल FIVR वोल्टेज या PL1/PL2 पावर सीमाएँ नहीं बदल सकता।",
                    ["es-ES"] = "Los ajustes guardados no indican cuáles están activos. Este panel no puede modificar el voltaje FIVR ni los límites PL1 y PL2.",
                    ["fr-FR"] = "Les réglages enregistrés ne reflètent pas forcément les réglages actifs. Ce panneau ne peut modifier ni la tension FIVR ni les limites PL1/PL2.",
                },
                ["Logical processors"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "逻辑处理器",
                    ["hi-IN"] = "लॉजिकल प्रोसेसर",
                    ["es-ES"] = "Procesadores lógicos",
                    ["fr-FR"] = "Processeurs logiques",
                },
                ["MSR source could not be verified."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "无法验证 MSR 数据来源。",
                    ["hi-IN"] = "MSR स्रोत की पुष्टि नहीं हो सकी।",
                    ["es-ES"] = "No se pudo verificar el origen de los datos de MSR.",
                    ["fr-FR"] = "Impossible de vérifier la source des données MSR.",
                },
                ["Local time · CPU busy · Windows estimate"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "本地时间 · 忙碌占比 · Windows 估算频率",
                    ["hi-IN"] = "स्थानीय समय · CPU का व्यस्त समय · Windows का फ़्रीक्वेंसी अनुमान",
                    ["es-ES"] = "Hora local · Ocupación de la CPU · Frecuencia estimada por Windows",
                    ["fr-FR"] = "Heure locale · Occupation CPU · Fréquence estimée par Windows",
                },
                ["Sampling stopped. Showing the last reading."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "已停止采样，当前显示最后一次读数。",
                    ["hi-IN"] = "नमूने लेना बंद कर दिया गया है। अंतिम रीडिंग दिखाई जा रही है।",
                    ["es-ES"] = "Muestreo detenido. Se muestra la última lectura.",
                    ["fr-FR"] = "Mesures arrêtées. La dernière valeur reste affichée.",
                },
                ["Turbo ratios by active core count · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "活跃核心数对应的睿频倍频 · {0}",
                    ["hi-IN"] = "सक्रिय कोर की संख्या के अनुसार टर्बो गुणक · {0}",
                    ["es-ES"] = "Multiplicadores turbo según el número de núcleos activos · {0}",
                    ["fr-FR"] = "Multiplicateurs turbo selon le nombre de cœurs actifs · {0}",
                },
                ["Effective clock · {0}"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "有效频率 · {0}",
                    ["hi-IN"] = "प्रभावी फ़्रीक्वेंसी · {0}",
                    ["es-ES"] = "Frecuencia efectiva · {0}",
                    ["fr-FR"] = "Fréquence effective · {0}",
                },
                ["CPU samples exported."] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "已导出 CPU 采样记录。",
                    ["hi-IN"] = "CPU के नमूने निर्यात किए गए।",
                    ["es-ES"] = "Se han exportado las muestras de la CPU.",
                    ["fr-FR"] = "Mesures du CPU exportées.",
                },
                ["Eco"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "节能", ["hi-IN"] = "इको", ["es-ES"] = "Eco", ["fr-FR"] = "Éco",
                },
                ["Quiet"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "静音", ["hi-IN"] = "शांत", ["es-ES"] = "Silencioso", ["fr-FR"] = "Silencieux",
                },
                ["Balanced"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "均衡", ["hi-IN"] = "संतुलित", ["es-ES"] = "Equilibrado", ["fr-FR"] = "Équilibré",
                },
                ["Performance"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "性能", ["hi-IN"] = "प्रदर्शन", ["es-ES"] = "Rendimiento", ["fr-FR"] = "Performance",
                },
                ["Beast"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "狂暴", ["hi-IN"] = "बीस्ट", ["es-ES"] = "Bestia", ["fr-FR"] = "Bête",
                },
                // T1: UiText's own zh row for "Boost Mode" is "Boost 模式"; the construction
                // sheet asks for 睿频模式, so override it (all five languages).
                ["Boost Mode"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "睿频模式", ["hi-IN"] = "बूस्ट मोड", ["es-ES"] = "Modo Boost", ["fr-FR"] = "Mode Boost",
                },
                // Switch state text (X4: every toggle reads 开 / 关, never 关闭 / 已启用 / 80%)
                ["On"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "开", ["hi-IN"] = "चालू", ["es-ES"] = "Activado", ["fr-FR"] = "Activé",
                },
                ["Off"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "关", ["hi-IN"] = "बंद", ["es-ES"] = "Desactivado", ["fr-FR"] = "Désactivé",
                },
                // Legacy alias: Core / the ViewModel still call the fifth mode "Turbo".
                ["Turbo"] = new(StringComparer.Ordinal)
                {
                    ["zh-CN"] = "狂暴", ["hi-IN"] = "बीस्ट", ["es-ES"] = "Bestia", ["fr-FR"] = "Bête",
                },

                // ── Home → GPU mode: the three modes (R4 rework) ───────────────────────
                // The row used to offer four tiles (Auto / Hybrid / Advanced Optimus / dGPU Only);
                // two of them were the same hardware state under different NVIDIA names. The three
                // that remain answer one question — which GPU drives the panel — and the English
                // source strings stay Hybrid / Integrated / dGPU Only while the zh rows say
                // 混合模式 / 核显模式 / 独显直连.
                //
                // Only zh-CN is overridden on purpose: the other four languages keep UiText's
                // existing rows for Hybrid and dGPU Only (Híbrido / dGPU seul / …), and a missing
                // language here falls through to UiText instead of showing English.
                ["Hybrid"] = new(StringComparer.Ordinal) { ["zh-CN"] = "混合模式" },
                ["Integrated"] = new(StringComparer.Ordinal) { ["zh-CN"] = "核显模式" },
                ["dGPU Only"] = new(StringComparer.Ordinal) { ["zh-CN"] = "独显直连" },

                // ── Theme page (appearance / window style / material / accent) ─────────
                // Chinese only on purpose: the other four languages fall back to the English
                // source through Translate() (UiText has no row, WinUIStrings is not used for
                // these) — that is the agreed policy for the new theme-page keys.
                ["Appearance"] = new(StringComparer.Ordinal) { ["zh-CN"] = "外观" },
                ["Appearance mode"] = new(StringComparer.Ordinal) { ["zh-CN"] = "外观模式" },
                ["Window style"] = new(StringComparer.Ordinal) { ["zh-CN"] = "窗口风格" },
                ["Follow system"] = new(StringComparer.Ordinal) { ["zh-CN"] = "跟随系统" },
                ["Material"] = new(StringComparer.Ordinal) { ["zh-CN"] = "材质" },
                ["Mica"] = new(StringComparer.Ordinal) { ["zh-CN"] = "云母" },
                ["Acrylic"] = new(StringComparer.Ordinal) { ["zh-CN"] = "亚克力" },
                ["Solid"] = new(StringComparer.Ordinal) { ["zh-CN"] = "纯色" },
                ["Accent colour"] = new(StringComparer.Ordinal) { ["zh-CN"] = "强调色" },
                ["Rounded"] = new(StringComparer.Ordinal) { ["zh-CN"] = "圆角" },
                ["Square"] = new(StringComparer.Ordinal) { ["zh-CN"] = "直角" },
                ["Dark surfaces, the default look."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "深色界面，默认外观。" },
                ["Light surfaces for a bright room."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "明亮环境用的浅色界面。" },
                ["Matches the Windows light / dark setting and follows it while Performix runs."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "跟随 Windows 的浅色/深色设置，运行期间随系统切换。" },
                ["Windows 11 draws a rounded window and rounded controls; Windows 10 squares both. Applied through DWM and the corner-radius tokens."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "Windows 11 是圆角窗口 + 圆角控件；Windows 10 全部直角。通过 DWM 与圆角令牌落地。" },
                ["Rounded window corner and 4 / 6 DIP control radii."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "圆角窗口与 4 / 6 DIP 控件圆角。" },
                ["Square window corner and square controls."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "直角窗口与直角控件。" },
                ["The backdrop behind the window. Mica and acrylic need a supported GPU driver; unsupported entries are greyed out and Performix falls back to a solid colour."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "窗口背后的材质。云母/亚克力需要受支持的显卡驱动；不支持的选项会灰显，并自动回落纯色。" },
                ["Used for selected tiles, switches, sliders and the primary button. Follow Windows or pick one of the preset colours."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "用于选中项、开关、滑块与主按钮。可跟随 Windows，或从预设颜色里挑一个。" },
                ["Open the colour palette."] = new(StringComparer.Ordinal) { ["zh-CN"] = "打开调色板。" },
                ["Pick an accent colour."] = new(StringComparer.Ordinal) { ["zh-CN"] = "选一个强调色" },
                // UX review item 5: the preset used to read "Fixed #3B82F6" — a hex code is not a
                // colour name, so the option now says what the colour looks like and keeps the
                // value in parentheses (the tooltip carries it too).
                ["Blue (#3B82F6)"] = new(StringComparer.Ordinal) { ["zh-CN"] = "蓝色（#3B82F6）" },
                ["Mica is not available on this system, so the window uses a solid colour."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "此系统不支持云母，窗口使用纯色。" },
                ["Acrylic is not available on this system, so the window uses a solid colour."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "此系统不支持亚克力，窗口使用纯色。" },
                ["Neither Mica nor acrylic is available on this system: the window uses a solid colour."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "此系统既不支持云母也不支持亚克力：窗口使用纯色。" },

                // ── Updates and About page ─────────────────────────────────────────
                ["Update"] = new(StringComparer.Ordinal) { ["zh-CN"] = "更新" },
                ["Update feed"] = new(StringComparer.Ordinal) { ["zh-CN"] = "更新源" },
                ["Not configured"] = new(StringComparer.Ordinal) { ["zh-CN"] = "未配置" },
                ["Configured"] = new(StringComparer.Ordinal) { ["zh-CN"] = "已配置" },
                ["Check for updates"] = new(StringComparer.Ordinal) { ["zh-CN"] = "检查更新" },
                ["About"] = new(StringComparer.Ordinal) { ["zh-CN"] = "关于" },
                ["Version"] = new(StringComparer.Ordinal) { ["zh-CN"] = "版本" },
                ["Build time"] = new(StringComparer.Ordinal) { ["zh-CN"] = "构建时间" },
                ["Architecture"] = new(StringComparer.Ordinal) { ["zh-CN"] = "架构" },
                ["Unknown"] = new(StringComparer.Ordinal) { ["zh-CN"] = "未知" },
                ["Open logs folder"] = new(StringComparer.Ordinal) { ["zh-CN"] = "打开日志目录" },
                // UX review item 14: the button used to say where the files are but not when a
                // user would want them. One clause for the troubleshooting case.
                ["Logs and crash reports live next to the executable (shell.log, crash.log). Open them when you report a problem."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "日志与崩溃报告位于程序目录（shell.log、crash.log）；遇到问题时从这里取。" },
                ["GPL-3.0. Performix is free software; third-party components are listed in THIRD-PARTY-NOTICES.md."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "GPL-3.0。Performix 是自由软件；第三方组件见 THIRD-PARTY-NOTICES.md。" },
                ["Version {0} · {1} channel"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "版本 {0} · {1} 通道" },

                // ── Update page: real state machine (check → download → verify → install) ──
                // Same policy: zh-CN rows here, the other four languages fall back to the
                // English source through Translate().
                ["Not checked"] = new(StringComparer.Ordinal) { ["zh-CN"] = "未检查" },
                ["Checking…"] = new(StringComparer.Ordinal) { ["zh-CN"] = "检查中…" },
                ["Up to date"] = new(StringComparer.Ordinal) { ["zh-CN"] = "已是最新" },
                ["Update available"] = new(StringComparer.Ordinal) { ["zh-CN"] = "有新版" },
                ["Downloading…"] = new(StringComparer.Ordinal) { ["zh-CN"] = "下载中…" },
                ["Verifying…"] = new(StringComparer.Ordinal) { ["zh-CN"] = "校验中…" },
                ["Ready to install"] = new(StringComparer.Ordinal) { ["zh-CN"] = "准备安装" },
                ["No release yet"] = new(StringComparer.Ordinal) { ["zh-CN"] = "暂无发布" },
                ["Update failed"] = new(StringComparer.Ordinal) { ["zh-CN"] = "更新失败" },
                ["Current version"] = new(StringComparer.Ordinal) { ["zh-CN"] = "当前版本" },
                ["Channel"] = new(StringComparer.Ordinal) { ["zh-CN"] = "通道" },
                ["Update source"] = new(StringComparer.Ordinal) { ["zh-CN"] = "更新源" },
                ["Published"] = new(StringComparer.Ordinal) { ["zh-CN"] = "发布时间" },
                ["Update notes"] = new(StringComparer.Ordinal) { ["zh-CN"] = "更新说明" },
                ["Check again"] = new(StringComparer.Ordinal) { ["zh-CN"] = "重新检查" },
                ["Download and install"] = new(StringComparer.Ordinal) { ["zh-CN"] = "下载并安装" },
                ["Cancel"] = new(StringComparer.Ordinal) { ["zh-CN"] = "取消" },
                ["Retry"] = new(StringComparer.Ordinal) { ["zh-CN"] = "重试" },
                ["Switch source and retry"] = new(StringComparer.Ordinal) { ["zh-CN"] = "换源重试" },
                ["Preparing to install…"] = new(StringComparer.Ordinal) { ["zh-CN"] = "准备安装…" },
                ["Verifying the update package…"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "正在校验更新包…" },
                ["{0} downloaded (total size unknown)"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "{0} 已下载（总大小未知）" },
                ["{0} / {1} · {2}"] = new(StringComparer.Ordinal) { ["zh-CN"] = "{0} / {1} · {2}" },
                ["{0} / {1} · {2} · {3} left"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "{0} / {1} · {2} · 剩余 {3}" },
                // Source labels (the ids stay English in logs; the page shows these).
                ["GitHub Releases"] = new(StringComparer.Ordinal) { ["zh-CN"] = "GitHub Releases" },
                ["GitHub raw"] = new(StringComparer.Ordinal) { ["zh-CN"] = "GitHub 原始文件" },
                ["npm registry"] = new(StringComparer.Ordinal) { ["zh-CN"] = "npm 官方源" },
                ["gh-proxy"] = new(StringComparer.Ordinal) { ["zh-CN"] = "gh-proxy 加速" },
                ["ghproxy.net"] = new(StringComparer.Ordinal) { ["zh-CN"] = "ghproxy.net 加速" },
                ["jsDelivr"] = new(StringComparer.Ordinal) { ["zh-CN"] = "jsDelivr 加速" },
                ["npmmirror"] = new(StringComparer.Ordinal) { ["zh-CN"] = "npmmirror 镜像" },
                ["Local test feed"] = new(StringComparer.Ordinal) { ["zh-CN"] = "本地测试源" },
                // Failure sentences the state machine reports verbatim.
                ["No release has been published on the update feed yet."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "更新源还没有发布任何版本。" },
                ["The update source is unavailable."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "更新源暂时不可用。" },
                ["The update manifest is incomplete: no asset carries both sizeBytes and sha256."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "更新清单不完整：没有任何资产同时带 sizeBytes 与 sha256。" },
                ["The update manifest carries no downloadable asset."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "更新清单里没有可下载的资产。" },
                ["The running version could not be read, so no update decision was made."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "读不出当前版本，因此没有做出更新判断。" },
                ["The update check failed."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "检查更新失败。" },
                ["The update check was cancelled."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "检查已取消。" },
                ["The update package has no usable download address."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "更新包没有可用的下载地址。" },
                ["The update server rejected the resume range; retrying from scratch."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "服务器拒绝了断点续传，改为重新下载。" },
                ["The downloaded update package is missing."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "已下载的更新包不存在。" },
                ["Verification failed: the file size does not match the manifest."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "校验失败：文件大小与清单不一致。" },
                ["Verification failed: the SHA-256 does not match the manifest."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "校验失败：SHA-256 与清单不一致。" },
                ["Verification failed: the file could not be read."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "校验失败：文件无法读取。" },
                ["Verification was cancelled."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "校验已取消。" },
                ["The verified update package is gone."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "已校验的更新包不存在。" },
                ["The update replacement script (scripts\\invoke-update.ps1) is missing next to Performix.exe."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "替换脚本缺失：Performix.exe 旁边没有 scripts\\invoke-update.ps1。" },
                ["The replacement script did not start."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "替换脚本未能启动。" },

                // ── Update page rework: target line, percent, one-sentence failures ──────
                // English is the source string (Translate returns it unchanged for en-US);
                // zh-CN rows live here. The failure sentences deliberately name the button the
                // user should press, because the card no longer prints the raw technical detail.
                ["New version publish time"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "新版发布时间" },
                ["New version {0}"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "新版本 {0}" },
                ["New version {0} · {1}"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "新版本 {0} · {1}" },
                ["Download and install {0}"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "下载并安装 {0}" },
                ["Download progress"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "下载进度" },
                ["{0}%"] = new(StringComparer.Ordinal) { ["zh-CN"] = "{0}%" },
                ["SHA-256 · expected {0}… · got {1}…"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "SHA-256 · 期望 {0}… · 实际 {1}…" },
                ["The update feed has no release yet. Click Retry to check again, or open the logs folder to see each attempt."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "更新源还没有发布任何版本。请点「重试」再查一次，或打开日志目录查看每次尝试。" },
                ["The update check failed. Click Retry to check again."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "检查更新失败。请点「重试」再检查一次。" },
                ["The download failed. Click Switch source and retry to use another address, or open the logs folder for details."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "下载失败。请点「换源重试」换一个下载地址，或打开日志目录查看详情。" },
                ["The package SHA-256 does not match the manifest, so the file was deleted. Click Switch source and retry to download it again."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "安装包的 SHA-256 与清单不一致，文件已删除。请点「换源重试」重新下载。" },
                ["The package size does not match the manifest, so the file was deleted. Click Switch source and retry to download it again."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "安装包大小与清单不一致，文件已删除。请点「换源重试」重新下载。" },
                ["The package could not be read, so verification did not finish. Click Switch source and retry to download it again."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "安装包无法读取，校验没有完成。请点「换源重试」重新下载。" },
                ["The downloaded package is gone. Click Switch source and retry to download it again."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "已下载的安装包不见了。请点「换源重试」重新下载。" },
                ["Verification was cancelled. Click Retry to download the package again."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "校验已取消。请点「重试」重新下载安装包。" },
                ["The package could not be verified. Click Switch source and retry to download it again."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "安装包未能通过校验。请点「换源重试」重新下载。" },
                ["The update could not be installed. Click Retry, or open the logs folder for details."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "更新安装未能启动。请点「重试」，或打开日志目录查看详情。" },
                ["The update failed. Click Retry to try again."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "更新失败。请点「重试」再试一次。" },

                // ── Automatic updates (Update page switch + the bottom-right status window) ──
                // The feature default is ON and the app may restart itself to install, so the
                // switch carries one sentence of prose; everything else is a state word or a
                // sentence the status window shows. English is the source string in the code and
                // the XAML; these rows are the zh-CN half of "both languages".
                ["Automatic updates"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "自动更新" },
                ["Checks for a new version after startup, downloads it and installs it while you are not busy. Off means Performix never goes online for updates."] =
                    new(StringComparer.Ordinal)
                    {
                        ["zh-CN"] = "启动后自动检查新版本，下载并在您空闲时安装。关闭后 Performix 不会为更新联网。",
                    },
                ["Checking for updates…"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "正在检查更新…" },
                ["Current version {0}"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "当前版本 {0}" },
                ["Update {0} found"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "发现新版本 {0}" },
                ["Starting the download…"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "正在开始下载…" },
                ["Update {0}"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "更新 {0}" },
                ["Downloading update {0}"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "正在下载更新 {0}" },
                ["Performix {0} is the newest version."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "Performix {0} 已是最新版本。" },
                ["Update {0} is ready"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "更新 {0} 已就绪" },
                ["It will be installed and Performix restarted once you are not busy."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "等您空闲时会自动安装并重启 Performix。" },
                ["Restarting to install {0}"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "即将重启安装 {0}" },
                ["Performix closes and reopens in a few seconds."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "Performix 会在几秒后关闭并重新打开。" },
                ["The update feed has no release yet. It will be checked again later."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "更新源还没有发布版本，稍后会再检查。" },
                ["The update check failed. It will be retried later."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "检查更新失败，稍后会重试。" },
                ["The download failed. It will be retried later."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "下载失败，稍后会重试。" },
                ["The downloaded package did not pass verification, so it was discarded."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "下载的安装包未通过校验，已丢弃。" },
                ["The update could not be installed. Open the Update page for details."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "更新安装未能启动，详情见更新页。" },
                ["The update failed. It will be retried later."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "更新失败，稍后会重试。" },

                // ── minVersion gate: the release cannot be applied over this build ────────
                // The machine's CanDownload is false in this state; these are the words for the
                // status line / block reason (the page owner wires them up).
                ["Needs manual install"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "需手动安装" },
                ["This update needs version {0} or newer. Install the full package manually instead of updating in place."] =
                    new(StringComparer.Ordinal)
                    {
                        ["zh-CN"] = "这个更新要求先有 {0} 或更高版本。请手动安装完整安装包，不能就地升级。",
                    },

                // ── First launch after a successful self-update (--updated-from) ──────────
                // The one-off toast is deliberate: it must not reappear on later launches.
                ["Updated to {0}"] = new(StringComparer.Ordinal) { ["zh-CN"] = "已更新到 {0}" },
                ["Previously version {0}"] = new(StringComparer.Ordinal) { ["zh-CN"] = "更新前版本 {0}" },

                // ── Settings restart: the six-section directory + the five sub-pages ───────
                // Same policy as the blocks above: English is the source string (Loc.T('…') in
                // the XAML), zh-CN lives here. English needs no row — Translate() returns the
                // source unchanged for en-US — so "both languages" means "the English source
                // in the page + the zh-CN row here".
                //
                // COPY DISCIPLINE (docs\UI-DESIGN-RULES.md §7): a settings page carries icon +
                // name + control. The only rows here that are prose are the ones that mark a
                // risky/irreversible action or an unimplemented switch — everything that merely
                // described a page ("Language, power, appearance…") was deleted with the
                // restructure, not renamed.
                ["Personalisation"] = new(StringComparer.Ordinal) { ["zh-CN"] = "个性化" },
                ["Services"] = new(StringComparer.Ordinal) { ["zh-CN"] = "服务" },

                // ── General: language catalogue + the two window-behaviour switches ────────
                ["Language"] = new(StringComparer.Ordinal) { ["zh-CN"] = "语言" },
                ["The list stays open for new languages: adding one means adding one table."] =
                    new(StringComparer.Ordinal)
                    { ["zh-CN"] = "语言列表保持开放：新增一种语言只需加一张翻译表。" },
                ["No translation table yet — this language is listed so a later PR can add it."] =
                    new(StringComparer.Ordinal)
                    { ["zh-CN"] = "尚无翻译表——列在这里是为了让后续 PR 补上它。" },
                ["Always on Top"] = new(StringComparer.Ordinal) { ["zh-CN"] = "总在最前" },
                ["Keeps the panel above other windows, and it stays open when you click another window."] =
                    new(StringComparer.Ordinal)
                    { ["zh-CN"] = "让面板始终显示在其他窗口之上，点到别的窗口时也不会收起。" },
                ["Special Key Wake"] = new(StringComparer.Ordinal) { ["zh-CN"] = "特殊键唤醒" },
                ["Press the Predator key in any app to open the panel. Press it again to hide it."] =
                    new(StringComparer.Ordinal)
                    { ["zh-CN"] = "在任意应用中按 Predator 键打开面板，再按一次收起。" },
                ["Local MCP Control"] = new(StringComparer.Ordinal) { ["zh-CN"] = "本机 MCP 控制" },
                ["Allows local AI agents to read telemetry and adjust power modes, fan curves, CPU scheduling, display and lighting through PerformixMcp.exe (current user only, no network port)."] =
                    new(StringComparer.Ordinal)
                    { ["zh-CN"] = "允许本机 AI Agent 通过 PerformixMcp.exe 读取状态并调整模式、风扇曲线、CPU 调度、显示与灯效（仅当前用户管道，不开放网络端口）。" },
                ["Run on Startup"] = new(StringComparer.Ordinal) { ["zh-CN"] = "开机启动" },
                // UX review item 13: the tooltip used to explain the elevated scheduled task.
                // What the user gets, not how it is registered.
                ["Starts Performix when Windows starts, so fan curves and lighting are already in effect."] =
                    new(StringComparer.Ordinal)
                    { ["zh-CN"] = "开机时自动启动 Performix，让风扇曲线与灯效开机即生效。" },

                // ── General: power configuration (merged from the old Power page) ──────────
                ["Power Configuration"] = new(StringComparer.Ordinal) { ["zh-CN"] = "电源配置" },
                ["On Battery"] = new(StringComparer.Ordinal) { ["zh-CN"] = "使用电池时" },
                ["On AC"] = new(StringComparer.Ordinal) { ["zh-CN"] = "使用电源时" },
                ["Battery Limit"] = new(StringComparer.Ordinal) { ["zh-CN"] = "电池充电限制" },
                ["Charge cap {0}%"] = new(StringComparer.Ordinal) { ["zh-CN"] = "充电上限 {0}%" },
                ["Energy Saver on Battery"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "使用电池时节能" },

                // ── Personalisation: the four Interface switches ───────────────────────────
                ["Interface"] = new(StringComparer.Ordinal) { ["zh-CN"] = "界面" },
                ["Rows of the expanded panel. Each switch hides its row immediately and is remembered."] =
                    new(StringComparer.Ordinal)
                    { ["zh-CN"] = "展开面板里的各个栏。开关立即生效，并会被记住。" },
                ["Status bar"] = new(StringComparer.Ordinal) { ["zh-CN"] = "状态条" },
                // The four fields of the status bar (Personalisation → Interface). Names only —
                // UI-DESIGN-RULES §7 — so there is nothing to translate but the name.
                ["Temperature"] = new(StringComparer.Ordinal) { ["zh-CN"] = "温度" },
                ["Usage"] = new(StringComparer.Ordinal) { ["zh-CN"] = "占用" },
                ["Frequency"] = new(StringComparer.Ordinal) { ["zh-CN"] = "频率" },
                ["Fan speed"] = new(StringComparer.Ordinal) { ["zh-CN"] = "风扇转速" },
                // HelpText (screen readers only, §7.4): the row is no longer fan-only.
                ["The read-only CPU / GPU telemetry row."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "只读的 CPU / GPU 遥测行。" },
                ["GPU bar"] = new(StringComparer.Ordinal) { ["zh-CN"] = "GPU 栏" },
                ["Refresh rate bar"] = new(StringComparer.Ordinal) { ["zh-CN"] = "刷新率栏" },
                ["Widget bar"] = new(StringComparer.Ordinal) { ["zh-CN"] = "小组件栏" },

                // ── Services page (brand-aware; the brand names are proper nouns) ──────────
                ["{0} services"] = new(StringComparer.Ordinal) { ["zh-CN"] = "{0} 服务" },
                ["Vendor services"] = new(StringComparer.Ordinal) { ["zh-CN"] = "厂商服务" },
                ["Detected {0} services"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "检测到的 {0} 服务" },
                ["Services found on this machine"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "本机找到的服务" },
                ["PSSvc is never stopped or disabled: fan RPM and mode switching depend on it."] =
                    new(StringComparer.Ordinal)
                    { ["zh-CN"] = "PSSvc 永远不会被停止或禁用：风扇转速与模式切换都依赖它。" },
                ["Stopping these services also stops {0}, the {1} hotkeys and part of the OEM fan control until you turn them back on."] =
                    new(StringComparer.Ordinal)
                    {
                        ["zh-CN"] = "停用这些服务后，{0}、{1} 热键和部分原厂风扇控制会一起失效，直到你重新打开。",
                    },
                ["Stopping the wrong vendor's services can break hotkeys, lighting and fan control, so this stays off until the vendor is identified."] =
                    new(StringComparer.Ordinal)
                    {
                        ["zh-CN"] = "停错厂商的服务可能弄坏热键、灯效与风扇控制，因此在识别出厂商前这项保持关闭。",
                    },
                ["The vendor could not be identified ({0}), so no vendor service is touched here."] =
                    new(StringComparer.Ordinal)
                    { ["zh-CN"] = "无法识别厂商（{0}），因此这里不会改动任何厂商服务。" },
                ["Managing {0} services is not implemented in this build: the list below is read only."] =
                    new(StringComparer.Ordinal)
                    { ["zh-CN"] = "本版本尚未实现 {0} 服务的停用：下面的列表只读。" },
                ["The vendor could not be identified, so no service list is shown."] =
                    new(StringComparer.Ordinal)
                    { ["zh-CN"] = "无法识别厂商，因此不显示服务列表。" },
                ["No {0} services were found on this machine."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "本机没有找到 {0} 服务。" },
                ["Running"] = new(StringComparer.Ordinal) { ["zh-CN"] = "运行中" },
                ["Disabled"] = new(StringComparer.Ordinal) { ["zh-CN"] = "已禁用" },
                // UX review item 8: "已停止" covered three different situations. Each row now
                // says which one it is: the service was never running, Performix stopped it, or
                // the machine does not even have it installed.
                ["Not running"] = new(StringComparer.Ordinal) { ["zh-CN"] = "原本未运行" },
                ["Stopped by Performix"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "已由 Performix 停止" },
                ["Not installed"] = new(StringComparer.Ordinal) { ["zh-CN"] = "未安装" },
                ["Unknown purpose"] = new(StringComparer.Ordinal) { ["zh-CN"] = "未知用途" },

                // UX review item 7: one line per known service, so the list is not fourteen bare
                // English identifiers. Unknown services are NOT described here — they show the
                // "Unknown purpose" row instead of a guess.
                ["Lighting control (keyboard and light bars)"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "灯效控制（键盘与灯条）" },
                ["Macro and hotkey support"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "宏与热键支持" },
                ["Hotkeys and system monitoring"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "热键与系统监控" },
                ["Quick Access shortcuts"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "快捷访问（Quick Access）功能" },
                ["Care Center background agent"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "Care Center 后台代理" },
                ["Device information agent"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "设备信息代理" },
                ["Enables Acer peripherals and sensors"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "启用 Acer 外设与传感器" },
                ["General Acer background service"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "Acer 通用后台服务" },
                ["Acer central service"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "Acer 中央服务" },
                ["Hardware control (fan and performance)"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "硬件控制（风扇与性能）" },
                ["Predator Sense main service"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "Predator Sense 主服务" },
                ["Acer smart assistant"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "Acer 智能助手" },
                ["Fan speed and mode switching (protected)"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "风扇转速与模式切换（受保护）" },

                // UX review item 3: the consequence line is red only while the services are
                // actually stopped; in the running state the same fact is a muted note.
                ["{0} is stopped now: the {1} hotkeys and part of the OEM fan control are unavailable until you turn this back on."] =
                    new(StringComparer.Ordinal)
                    {
                        ["zh-CN"] = "已停止 {0}：{1} 热键与部分原厂风扇控制现在不可用，重新打开即可恢复。",
                    },

                // UX review item 2: the confirmation dialog in front of the batch stop.
                ["Stop {0} services?"] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "停止 {0} 服务？" },
                ["Stop services"] = new(StringComparer.Ordinal) { ["zh-CN"] = "停止服务" },
                ["You can turn them back on from this page at any time."] =
                    new(StringComparer.Ordinal) { ["zh-CN"] = "随时可以在这个页面重新打开。" },

                // ── About page ────────────────────────────────────────────────────────────
                ["Repository"] = new(StringComparer.Ordinal) { ["zh-CN"] = "仓库" },
                ["Open repository"] = new(StringComparer.Ordinal) { ["zh-CN"] = "打开仓库" },
                ["Version {0}"] = new(StringComparer.Ordinal) { ["zh-CN"] = "版本 {0}" },
            };

        // ── New keys introduced by the WinUI shell (zh-CN only; others fall back to English)
        private static readonly Dictionary<string, string> WinUIStrings = new(StringComparer.Ordinal)
        {
            ["Home"] = "首页",
            ["Expand"] = "展开",
            ["Collapse"] = "收起",
            ["Bal"] = "均衡",
            ["Perf"] = "性能",
            ["Adv"] = "高级",
            ["dGPU"] = "独显",
            ["Current mode"] = "当前模式",
            // TOAST-ANIMATION-SPEC §3 accessibility announcement ("已切换到狂暴模式").
            // The mode name is passed in already localized, so only the frame is translated.
            ["Switched to {0} mode"] = "已切换到{0}模式",
            ["Refresh rate"] = "刷新率",
            ["Auto refresh"] = "自动刷新",
            ["Live telemetry"] = "实时遥测",
            ["Navigation"] = "导航",
            ["Skeleton"] = "骨架页",

            // ── Missing source keys reported by the S3/S4/S5 page owners ─────────────
            // These strings are already used by the pages; without a row here the zh-CN UI
            // falls back to English. Only zh-CN is covered (same policy as the rows above).
            ["Switch to Custom or Curve mode to edit the curve."] = "切换到自定义或曲线模式后才能编辑曲线。",
            ["Drag a point to change its duty; x is temperature 20–110 °C."] = "拖动节点调整转速；横轴为 20–110 °C 的温度。",
            ["Restore Defaults"] = "恢复默认",
            ["Undo curve edit"] = "撤销曲线编辑",
            ["Redo curve edit"] = "重做曲线编辑",
            ["Show original curve"] = "对比原始曲线",
            ["The dashed line shows the curve when you opened this profile."] = "虚线表示本次打开该档位时的曲线。",
            ["CPU curve point"] = "CPU 曲线节点",
            ["GPU curve point"] = "GPU 曲线节点",
            ["CPU temperature in degrees Celsius"] = "CPU 温度（摄氏度）",
            ["GPU temperature in degrees Celsius"] = "GPU 温度（摄氏度）",
            ["CPU fan duty in percent"] = "CPU 风扇占空比（百分比）",
            ["GPU fan duty in percent"] = "GPU 风扇占空比（百分比）",
            ["Curve preview at the current temperature. Estimated RPM uses PH317-55 calibration."] = "按当前温度预览曲线。仅 PH317-55 机型显示标定估算转速。",
            ["Fan settings are unavailable: the shell ViewModel is missing."] = "风扇设置不可用：缺少界面 ViewModel。",
            ["Editing {0} · current mode unavailable"] = "正在编辑 {0} · 暂时无法读取当前模式",
            ["Switching power mode…"] = "正在切换性能模式…",
            ["Edit GPU offsets"] = "编辑 GPU 偏移",
            ["Editing does not change the GPU. Apply writes the offsets now. Restore resets the GPU and clears only this mode's saved offsets."] = "编辑开关不改变显卡状态。应用会立即写入偏移，恢复会将显卡偏移归零，并仅清除当前模式的已存偏移。",
            ["GPU now · Core {0} MHz · Memory {1} MHz"] = "当前偏移 · 核心 {0} MHz · 显存 {1} MHz",
            ["Restore this mode"] = "恢复本档",
            ["GPU reset, but the saved offsets could not be cleared."] = "显卡已归零，但保存的偏移未能清除。",
            ["The active power mode changed. Try again."] = "当前性能模式已变化，请重试。",
            ["Select a key by name"] = "按名称选择按键",
            ["Expand editor"] = "展开编辑器",
            ["Compact editor"] = "收窄编辑器",
            ["Diagnostics"] = "运行诊断",
            ["Refresh diagnostics"] = "刷新诊断",
            ["Copy diagnostics"] = "复制诊断",
            ["Diagnostics copied"] = "诊断信息已复制",
            ["Could not copy diagnostics"] = "复制失败，请重试",
            ["Model"] = "机型",
            ["Last sensor sample"] = "最近采样",
            ["Fan profile"] = "风扇配置",
            ["App binding"] = "应用绑定",
            ["Power mode"] = "性能模式",
            ["Paused"] = "已暂停",
            ["GPU clock offsets"] = "GPU 频率偏移",
            ["Supported"] = "支持",
            ["Unconfirmed"] = "未确认",
            ["Keyboard hook"] = "键盘钩子",
            ["Installed"] = "已安装",
            ["MCP server"] = "MCP 服务",
            ["Stopped"] = "已停止",
            ["Snapshot at {0}"] = "快照时间 {0}",
            ["Auto"] = "自动",
            ["Zone color"] = "分区颜色",
            ["Saved."] = "已保存。",
            ["Reset lighting settings"] = "重置灯光设置",
            ["Reset to defaults"] = "恢复默认",
            ["Restore the built-in keyboard and logo lighting to their defaults?"] = "要把键盘和 Logo 灯效恢复为默认值吗？",
            ["This lighting mode has no animation speed."] = "该灯效模式没有动画速度。",
            ["This lighting mode does not randomise colours."] = "该灯效模式不支持随机颜色。",

            // ── Lighting device status line ─────────────────────────────────────────
            // The status text is composed in the ViewModel / Core (LightingDeviceStatus and
            // LightingDeviceInfo.Details), so these are the exact strings it can produce;
            // the page passes the value through Loc.T, which falls back to English for
            // anything not listed here (other LED counts, error messages with a message tail).
            ["Detecting lighting devices…"] = "正在检测灯光设备…",
            ["Discovering lighting devices…"] = "正在发现灯光设备…",
            ["Using built-in keyboard lighting."] = "使用内置键盘灯光。",
            ["Keyboard with 4 independent color zones"] = "键盘 4 个独立分区。",
            ["Keyboard with 3 independent color zones"] = "键盘 3 个独立分区。",
            ["Colors apply to this bar. Hardware animations affect all light bars."] = "颜色作用于该灯条；硬件动画影响所有灯条。",
            ["Applied."] = "已应用。",

            // ── R3: tuning labels / controls that have no UiText row ────────────────
            // (UiText already carries Boost Mode / Fan Policy / Apply to Current Mode /
            //  Reset CPU schedules / Open Curve Editor / Power source / GPU Mode with
            //  all five languages; the pages had the wrong capitalisation, which is why they
            //  rendered in English. Those call sites were fixed instead of duplicated here.)
            ["Max processor state (%)"] = "最大处理器状态 (%)",
            ["EPP preference (0 perf - 100 power)"] = "能效偏好（0 性能 – 100 节能）",
            ["EPP preference"] = "能效偏好",
            ["GPU mode is not readable on this hardware (no MUX / DDS)."] = "此硬件不支持独显直连（无 MUX / DDS），GPU 模式不可读。",

            // ── Home → GPU mode: tile tooltips ──────────────────────────────────────
            // The tile itself carries icon + name only (UI-DESIGN-RULES §7). These sentences are
            // the tooltip / HelpText: what the mode does when it is selectable, and why the tile
            // is disabled when it is not (§7.2 exception 3 — a greyed control must say why).
            // The ViewModel produces the English source strings (ViewModels\MainViewModel.Gpu.cs,
            // class GpuModeText) and the page runs them through Loc.T.
            ["The integrated GPU drives the display; the discrete GPU renders for apps that ask for it."] =
                "显示由核显输出，独显在应用需要时参与渲染。",
            ["Only the integrated GPU is used; the discrete GPU is switched off."] =
                "只使用核显，独显关闭。",
            ["The display is wired straight to the discrete GPU."] =
                "显示直接由独显输出。",
            ["This machine has no GPU switching hardware (MUX), so only Hybrid mode is available."] =
                "这台机器没有显卡切换硬件（MUX），只能用混合模式。",
            ["No NVIDIA or firmware API on this machine exposes an integrated-GPU-only mode, so it is not supported in this version."] =
                "本机的 NVIDIA 与固件接口都没有提供「仅核显」模式，此版本不支持。",
            ["This machine does not report a hybrid display path, so Hybrid mode cannot be selected."] =
                "本机没有报告混合显示通路，无法选择混合模式。",
            ["The machine booted straight into dGPU-only mode, so no integrated GPU can drive the display."] =
                "机器以独显直连方式启动，没有核显可以输出显示。",
            ["This GPU mode is not available on this machine."] =
                "本机不支持这个 GPU 模式。",
            ["Core parking min (%)"] = "核心驻留下限 (%)",
            ["Core parking max (%)"] = "核心驻留上限 (%)",
            ["Core clock offset (MHz)"] = "核心频率偏移 (MHz)",
            ["Memory clock offset (MHz)"] = "显存频率偏移 (MHz)",
            ["Restore Default 0/0 MHz"] = "恢复默认 (0/0 MHz)",
            ["Fan mode"] = "风扇模式",
            ["Max"] = "最大",
            ["Custom"] = "自定义",
            ["Curve"] = "曲线",
            ["Profile Mode"] = "配置模式",
            ["Live RPM"] = "实时转速",
            ["Ramp up (%/s)"] = "上升斜率 (%/秒)",
            ["Ramp down (%/s)"] = "下降斜率 (%/秒)",
            ["Hysteresis (C)"] = "迟滞 (°C)",
            ["Clamp to Grid (5 %)"] = "吸附到 5% 网格",
            ["Auto Apply"] = "自动应用",
            ["Color"] = "颜色",
            ["Backlight Timeout"] = "背光超时",
            ["seconds"] = "秒",
            ["Limit 80%"] = "上限 80%",
            ["Aggressive"] = "激进",
            ["Efficient Enabled"] = "高效启用",
            ["Efficient Aggressive"] = "高效激进",
            ["Aggressive At Guaranteed"] = "保证值激进",
            ["Efficient Aggressive At Guaranteed"] = "保证值高效激进",
            ["GPU overclocking is off: turn it on to edit the clock offsets."] = "GPU 超频已关闭：打开后才能编辑频率偏移。",

            // ── UX review item 10: the three CPU scheduling parameters that have no
            //    user-facing meaning. The explanation is a tooltip on the row's "?" dot, not a
            //    second line on the card (docs\UI-DESIGN-RULES.md §7.1).
            ["Windows keeps at least this share of cores awake. Lower values let more cores sleep: less power, less performance headroom."] =
                "Windows 至少保持唤醒的核心比例。调低可让更多核心休眠：更省电，但性能余量更小。",
            ["The most cores Windows may park. 100 % keeps every core available; lower it only when you want a hard cap on parked cores."] =
                "Windows 允许驻留（休眠）的核心比例上限。100% 表示全部核心随时可用；只有想限制驻留核心数时才调低。",
            ["Energy Performance Preference: 0 leans towards performance, 100 towards power saving. Windows scales between the two."] =
                "能效偏好：0 偏向性能，100 偏向省电，Windows 在两者之间调节。",

            // ── UX review item 15: the live data card says when it was read, and says so when
            //    the read failed instead of leaving stale numbers on screen.
            ["Updated just now"] = "刚刚更新",
            ["Updated {0} s ago"] = "{0} 秒前更新",
            ["Last update {0} s ago · data may be stale"] = "上次更新 {0} 秒前 · 数据可能已失效",
            ["No live data: the sensor read failed."] = "暂无实时数据：传感器读取失败。",

            // ── S6: overlay page (MetricsWindow port) ───────────────────────────────
            // Every metric / position / theme label already has a UiText row in all five
            // languages (CPU Temperature (°C), GPU Fan (RPM), Left/Center/Right, Dark/White …).
            // Only the strings that are new to this page are collected here.
            ["Position"] = "位置",
            ["Graph"] = "曲线",
            ["Remove slot"] = "移除槽位",
            ["Refresh interval"] = "刷新间隔",
            ["1 s (fixed)"] = "1 秒（固定）",
            ["Fixed by the telemetry coordinator: the overlay samples once per second."] =
                "由遥测协调器固定：浮窗每秒采样一次。",
            ["No overlay slots configured. Click + Add Slot to add metrics."] =
                "还没有配置指标槽位。点「添加插槽」加一条。",
        };
    }
}
