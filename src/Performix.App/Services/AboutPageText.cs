using System;
using System.Collections.Generic;

namespace PreySense.Frontend.Services
{
    public static partial class LocalizationService
    {
        internal static readonly Dictionary<string, Dictionary<string, string>> AboutPageStrings =
            new(StringComparer.Ordinal)
            {
                ["Version"] =
                    AboutText("版本", "संस्करण", "Versión", "Version"),
                ["Build time"] =
                    AboutText("构建时间", "बिल्ड का समय", "Fecha de compilación", "Date de compilation"),
                ["Architecture"] =
                    AboutText("架构", "आर्किटेक्चर", "Arquitectura", "Architecture"),
                ["Open repository"] =
                    AboutText("在 GitHub 查看源代码", "GitHub पर सोर्स कोड खोलें", "Ver el código en GitHub", "Voir le code sur GitHub"),
                ["Performix is free software under GPL-3.0. See THIRD-PARTY-NOTICES.md for third-party components."] =
                    AboutText("Performix 以 GPL-3.0 许可发布。第三方组件见 THIRD-PARTY-NOTICES.md。", "Performix, GPL-3.0 के तहत उपलब्ध मुक्त सॉफ़्टवेयर है। अन्य घटकों के लिए THIRD-PARTY-NOTICES.md देखें।", "Performix es software libre bajo la licencia GPL-3.0. Consulta los componentes de terceros en THIRD-PARTY-NOTICES.md.", "Performix est un logiciel libre sous licence GPL-3.0. Les composants tiers figurent dans THIRD-PARTY-NOTICES.md."),
                ["Troubleshooting"] =
                    AboutText("问题排查", "समस्या निवारण", "Solución de problemas", "Dépannage"),
                ["Open logs folder"] =
                    AboutText("打开日志文件夹", "लॉग फ़ोल्डर खोलें", "Abrir carpeta de registros", "Ouvrir le dossier des journaux"),
                ["Find activity in shell.log and crash reports in crash.log."] =
                    AboutText("运行记录在 shell.log，崩溃报告在 crash.log。", "गतिविधि के लिए shell.log और क्रैश रिपोर्ट के लिए crash.log देखें।", "Consulta la actividad en shell.log y los errores de cierre en crash.log.", "Consultez l’activité dans shell.log et les rapports de plantage dans crash.log."),
                ["Could not open the logs folder. Check your access to this folder."] =
                    AboutText("无法打开日志文件夹，请检查访问权限。", "लॉग फ़ोल्डर नहीं खुला। इसकी पहुँच की अनुमति जाँचें।", "No se pudo abrir la carpeta de registros. Revisa los permisos.", "Impossible d’ouvrir le dossier des journaux. Vérifiez les droits d’accès."),
                ["Diagnostics"] =
                    AboutText("运行诊断", "निदान", "Diagnóstico", "Diagnostic"),
                ["View and copy device and app status."] =
                    AboutText("查看或复制设备和应用的运行状态。", "डिवाइस और ऐप की स्थिति देखें और कॉपी करें।", "Consulta y copia el estado del equipo y de la aplicación.", "Consultez et copiez l’état de l’appareil et de l’application."),
                ["Refresh"] =
                    AboutText("刷新", "रीफ़्रेश करें", "Actualizar", "Actualiser"),
                ["Copy"] =
                    AboutText("复制", "कॉपी करें", "Copiar", "Copier"),
                ["Refresh diagnostics"] =
                    AboutText("刷新诊断信息", "निदान रीफ़्रेश करें", "Actualizar diagnóstico", "Actualiser le diagnostic"),
                ["Copy diagnostics"] =
                    AboutText("复制诊断信息", "निदान कॉपी करें", "Copiar diagnóstico", "Copier le diagnostic"),
                ["Diagnostics copied"] =
                    AboutText("诊断信息已复制", "निदान कॉपी हो गया", "Diagnóstico copiado", "Diagnostic copié"),
                ["Could not copy diagnostics"] =
                    AboutText("复制失败，请重试。", "निदान कॉपी नहीं हो सका।", "No se pudo copiar el diagnóstico.", "Impossible de copier le diagnostic."),
                ["Snapshot at {0}"] =
                    AboutText("采集时间 {0}", "स्नैपशॉट का समय {0}", "Captura del {0}", "Relevé du {0}"),
                ["Model"] =
                    AboutText("机型", "मॉडल", "Modelo", "Modèle"),
                ["Last sensor sample"] =
                    AboutText("最近采样", "पिछली सेंसर रीडिंग", "Última lectura del sensor", "Dernier relevé des capteurs"),
                ["Fan profile"] =
                    AboutText("风扇配置", "पंखे की प्रोफ़ाइल", "Perfil del ventilador", "Profil de ventilation"),
                ["App binding"] =
                    AboutText("应用绑定", "ऐप से जुड़ा", "Vinculación de la aplicación", "Association à une application"),
                ["Power mode"] =
                    AboutText("性能模式", "पावर मोड", "Modo de energía", "Mode d’alimentation"),
                ["Paused"] =
                    AboutText("已暂停", "रुका हुआ", "En pausa", "En pause"),
                ["GPU clock offsets"] =
                    AboutText("GPU 频率偏移", "GPU क्लॉक ऑफ़सेट", "Ajuste de frecuencia de GPU", "Décalages de fréquence du GPU"),
                ["Supported"] =
                    AboutText("支持", "समर्थित", "Compatible", "Pris en charge"),
                ["Unconfirmed"] =
                    AboutText("未确认", "अपुष्ट", "Sin confirmar", "Non confirmé"),
                ["Keyboard hook"] =
                    AboutText("键盘钩子", "कीबोर्ड हुक", "Enlace del teclado", "Interception du clavier"),
                ["Installed"] =
                    AboutText("已安装", "इंस्टॉल है", "Instalado", "Installé"),
                ["Not installed"] =
                    AboutText("未安装", "इंस्टॉल नहीं है", "Sin instalar", "Non installé"),
                ["Special Key Wake"] =
                    AboutText("特殊键唤醒", "विशेष कुंजी से जगाएँ", "Activación con tecla especial", "Réveil par touche spéciale"),
                ["MCP server"] =
                    AboutText("MCP 服务", "MCP सर्वर", "Servidor MCP", "Serveur MCP"),
                ["Running"] =
                    AboutText("运行中", "चल रहा है", "En ejecución", "En cours d’exécution"),
                ["Stopped"] =
                    AboutText("已停止", "बंद", "Detenido", "Arrêté"),
            };

        private static Dictionary<string, string> AboutText(string zh, string hi, string es, string fr)
            => new(StringComparer.Ordinal)
            {
                ["zh-CN"] = zh,
                ["hi-IN"] = hi,
                ["es-ES"] = es,
                ["fr-FR"] = fr,
            };
    }
}
