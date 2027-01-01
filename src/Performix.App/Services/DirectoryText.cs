using System;
using System.Collections.Generic;

namespace PreySense.Frontend.Services;

public static partial class LocalizationService
{
    internal static readonly Dictionary<string, Dictionary<string, string>> DirectoryStrings =
        new(StringComparer.Ordinal)
        {
            ["Search settings"] = DirectoryText("搜索设置", "Buscar ajustes", "Rechercher un paramètre", "सेटिंग खोजें"),
            ["Hardware"] = DirectoryText("设备与性能", "Dispositivo y rendimiento", "Appareil et performances", "डिवाइस और प्रदर्शन"),
            ["Application"] = DirectoryText("应用", "Aplicación", "Application", "ऐप"),
            ["Search results"] = DirectoryText("搜索结果", "Resultados", "Résultats", "खोज परिणाम"),
            ["Other settings on this page"] = DirectoryText("同页的其他设置", "Más ajustes de esta página", "Autres paramètres de cette page", "इस पेज की अन्य सेटिंग"),
            ["No settings found"] = DirectoryText("没有找到匹配的设置", "No se encontraron ajustes", "Aucun paramètre trouvé", "कोई सेटिंग नहीं मिली"),
            ["Try a shorter term, like USB or CPU."] = DirectoryText("试试更短的词，比如 USB 或降压。", "Prueba con USB o CPU.", "Essayez un mot plus court, comme USB ou CPU.", "USB या CPU जैसा छोटा शब्द आज़माएँ।"),
            ["Clear search"] = DirectoryText("清空搜索", "Borrar búsqueda", "Effacer la recherche", "खोज साफ़ करें"),
            ["Back to {0}"] = DirectoryText("返回{0}", "Volver a {0}", "Retour à {0}", "{0} पर वापस जाएँ"),
            ["{0} mode is active, but Windows power settings were not fully applied. {1}"] =
                DirectoryText("已切换到{0}，但 Windows 电源设置未全部应用。{1}", "Modo {0} activo. No se aplicaron todos los ajustes de energía de Windows. {1}", "Mode {0} actif. Certains paramètres d’alimentation Windows ne sont pas appliqués. {1}", "{0} मोड चालू है। Windows की कुछ पावर सेटिंग लागू नहीं हुईं। {1}"),
            ["Battery Energy Saver could not be applied to the current Windows power plan."] =
                DirectoryText("无法为当前 Windows 电源计划设置电池节能。", "No se pudo aplicar el ahorro de batería al plan actual.", "Impossible d’appliquer l’économiseur de batterie au mode actif.", "मौजूदा पावर प्लान में बैटरी सेवर लागू नहीं हुआ।"),
            ["Could not activate {0}. CPU settings were left unchanged."] =
                DirectoryText("未能启用“{0}”。CPU 调度保持原样。", "No se pudo activar {0}. La CPU se mantiene sin cambios.", "Impossible d’activer {0}. Les paramètres CPU sont inchangés.", "{0} चालू नहीं हुआ। CPU सेटिंग नहीं बदलीं।"),
            ["Could not apply the Windows power plan or CPU schedule."] =
                DirectoryText("无法应用 Windows 电源计划或 CPU 调度。", "No se pudo aplicar el plan o la programación de CPU.", "Impossible d’appliquer le mode ou les réglages CPU.", "पावर प्लान या CPU शेड्यूल लागू नहीं हुआ।"),
            ["Windows selected the power plan but could not apply its CPU schedule."] =
                DirectoryText("已切换电源计划，CPU 调度未能应用。", "Plan seleccionado. No se pudo aplicar la programación de CPU.", "Mode sélectionné. Les réglages CPU n’ont pas été appliqués.", "पावर प्लान चुना गया। CPU शेड्यूल लागू नहीं हुआ।"),
            ["Switch to this mode and its Windows power plan before applying CPU settings."] =
                DirectoryText("请先切换到该档位和对应的 Windows 电源计划，再应用 CPU 设置。", "Selecciona el modo y su plan de Windows antes de aplicar los ajustes de CPU.", "Activez ce mode et son plan Windows avant de régler le CPU.", "CPU सेटिंग से पहले यह मोड और इसका Windows पावर प्लान चुनें।"),
            ["Performance and Beast require a maximum processor state of 100% when plugged in."] =
                DirectoryText("性能与狂暴档接电时，最大处理器状态须为 100%。", "Rendimiento y Bestia requieren un máximo del 100 % con el equipo enchufado.", "Sur secteur, les modes Performance et Bête exigent un maximum de 100 %.", "पावर से जुड़े होने पर प्रदर्शन और बीस्ट मोड में CPU की अधिकतम स्थिति 100% होनी चाहिए।"),
            ["Ultimate performance uses a 100% minimum on AC."] =
                DirectoryText("卓越性能计划的接电最小处理器状态为 100%。", "Rendimiento máximo usa un mínimo del 100 % con alimentación externa.", "Performances optimales utilise un minimum de 100 % sur secteur.", "पावर से जुड़े होने पर सर्वोच्च प्रदर्शन में न्यूनतम CPU स्थिति 100% है।"),
            ["CPU power changes are unavailable in the hardware preview."] =
                DirectoryText("硬件预览模式不会修改 CPU 电源设置。", "La vista previa no permite cambiar la energía de la CPU.", "La prévisualisation ne modifie pas l’alimentation du CPU.", "हार्डवेयर प्रीव्यू में CPU पावर सेटिंग नहीं बदलतीं।"),
            ["Could not save the CPU schedule."] =
                DirectoryText("无法保存 CPU 调度。", "No se pudo guardar la programación de CPU.", "Impossible d’enregistrer les réglages CPU.", "CPU शेड्यूल सहेजा नहीं जा सका।"),
            ["Could not reset the CPU schedules."] =
                DirectoryText("无法重置 CPU 调度。", "No se pudo restablecer la programación de CPU.", "Impossible de réinitialiser les réglages CPU.", "CPU शेड्यूल रीसेट नहीं हो सके।"),
            ["Power modes, charging limit and USB"] = DirectoryText("接电与电池档位、充电上限、USB 供电", "Modos de energía, límite de carga y USB", "Modes d’alimentation, charge et USB", "पावर मोड, चार्ज सीमा और USB"),
            ["CPU scheduling, undervolting and GPU clocks"] = DirectoryText("CPU 调度、功耗与降压、GPU 超频", "CPU, voltaje y frecuencias de GPU", "CPU, tension et fréquences du GPU", "CPU शेड्यूल, वोल्टेज और GPU क्लॉक"),
            ["Background services and their status"] = DirectoryText("后台服务列表与运行状态", "Servicios en segundo plano y estado", "Services en arrière-plan et état", "बैकग्राउंड सेवाएँ और स्थिति"),
            ["Language, startup, shortcuts and MCP"] = DirectoryText("语言、开机启动、快捷键、MCP", "Idioma, inicio, atajos y MCP", "Langue, démarrage, raccourcis et MCP", "भाषा, स्टार्टअप, शॉर्टकट और MCP"),
            ["Theme, accent colour and home panel"] = DirectoryText("主题、强调色、主页显示内容", "Tema, color y panel de inicio", "Thème, couleur et panneau d’accueil", "थीम, रंग और होम पैनल"),
            ["Check for updates and manage downloads"] = DirectoryText("检查新版本、管理自动更新", "Buscar versiones y gestionar descargas", "Versions et téléchargements", "अपडेट जाँचें और डाउनलोड प्रबंधित करें"),
            ["CPU scheduling"] = DirectoryText("CPU 调度", "Programación de CPU", "Planification du CPU", "CPU शेड्यूलिंग"),
            ["Maximum CPU frequency"] = DirectoryText("CPU 最高频率", "Frecuencia máxima de CPU", "Fréquence maximale du CPU", "CPU की अधिकतम आवृत्ति"),
            ["CPU boost mode"] = DirectoryText("CPU 睿频模式", "Modo turbo de CPU", "Mode boost du CPU", "CPU बूस्ट मोड"),
            ["Energy preference (EPP)"] = DirectoryText("能效偏好 (EPP)", "Preferencia energética (EPP)", "Préférence énergétique (EPP)", "ऊर्जा वरीयता (EPP)"),
            ["GPU overclocking"] = DirectoryText("GPU 超频", "Overclock de GPU", "Surcadençage du GPU", "GPU ओवरक्लॉकिंग"),
            ["FPS counter"] = DirectoryText("显示帧率", "Contador de FPS", "Compteur d’IPS", "FPS काउंटर"),
            ["Additional lighting devices are unavailable with this hardware provider."] =
                DirectoryText("当前硬件接口不支持其他灯光设备。", "No hay otros dispositivos de iluminación disponibles.", "Aucun autre périphérique d’éclairage n’est disponible.", "अन्य लाइटिंग डिवाइस उपलब्ध नहीं हैं।"),
            ["Personalisation"] = DirectoryText("个性化", "Personalización", "Personnalisation", "वैयक्तिकरण"),
            ["General"] = DirectoryText("常规", "General", "Général", "सामान्य"),
            ["Update"] = DirectoryText("更新", "Actualización", "Mise à jour", "अपडेट"),
            ["About"] = DirectoryText("关于", "Acerca de", "À propos", "परिचय"),
            ["Tuning"] = DirectoryText("性能调校", "Rendimiento", "Réglages", "ट्यूनिंग"),
            ["Lighting"] = DirectoryText("灯光", "Iluminación", "Éclairage", "लाइटिंग"),
            ["Overlay"] = DirectoryText("浮窗", "Superposición", "Superposition", "ओवरले"),
            ["Fans"] = DirectoryText("风扇", "Ventiladores", "Ventilateurs", "पंखे")
        };

    private static Dictionary<string, string> DirectoryText(string zh, string es, string fr, string hi) =>
        new(StringComparer.Ordinal) { ["zh-CN"] = zh, ["es-ES"] = es, ["fr-FR"] = fr, ["hi-IN"] = hi };
}
