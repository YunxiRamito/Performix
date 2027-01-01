using System;
using System.Collections.Generic;

namespace PreySense.Frontend.Services;

public static partial class LocalizationService
{
    internal static readonly Dictionary<string, Dictionary<string, string>> GeneralPageStrings =
        new(StringComparer.Ordinal)
        {
            ["Language and startup"] =
                GeneralText("语言与启动", "भाषा और स्टार्टअप", "Idioma e inicio", "Langue et démarrage"),
            ["Language"] =
                GeneralText("语言", "भाषा", "Idioma", "Langue"),
            ["This translation is not available yet."] =
                GeneralText("暂不支持此语言。", "इस भाषा का अनुवाद अभी उपलब्ध नहीं है।", "Esta traducción aún no está disponible.", "Cette traduction n’est pas encore disponible."),
            ["Run on Startup"] =
                GeneralText("开机启动", "स्टार्टअप पर चलाएँ", "Iniciar con Windows", "Lancer au démarrage"),
            ["This test build leaves the installed app's startup task unchanged."] =
                GeneralText("测试版不会更改正式版的开机启动任务。", "यह परीक्षण संस्करण इंस्टॉल किए गए ऐप का स्टार्टअप कार्य नहीं बदलता।", "Esta versión de prueba conserva la tarea de inicio de la aplicación instalada.", "Cette version de test conserve la tâche de démarrage de l’application installée."),
            ["Start in the system tray when you sign in."] =
                GeneralText("登录 Windows 后在系统托盘运行。", "साइन इन करते ही सिस्टम ट्रे में चलाएँ।", "Iniciar en la bandeja del sistema al entrar en Windows.", "Démarrer dans la zone de notification à l’ouverture de session."),
            ["Window and shortcuts"] =
                GeneralText("窗口与快捷键", "विंडो और शॉर्टकट", "Ventana y accesos directos", "Fenêtre et raccourcis"),
            ["Keep panel on top"] =
                GeneralText("面板置顶", "पैनल सबसे ऊपर रखें", "Mantener el panel encima", "Garder le panneau au premier plan"),
            ["Keep the panel open when switching apps."] =
                GeneralText("切换应用时保持面板可见。", "ऐप बदलने पर भी पैनल खुला रखें।", "Mantener el panel visible al cambiar de aplicación.", "Laisser le panneau ouvert en changeant d’application."),
            ["Predator key"] =
                GeneralText("Predator 快捷键", "Predator कुंजी", "Tecla Predator", "Touche Predator"),
            ["Press to open the panel. Press again to hide it."] =
                GeneralText("按一下打开面板，再按一下隐藏。", "पैनल खोलने के लिए दबाएँ। छिपाने के लिए दोबारा दबाएँ।", "Pulsa para abrir el panel. Pulsa de nuevo para ocultarlo.", "Appuyez pour ouvrir le panneau. Appuyez de nouveau pour le masquer."),
            ["App connections"] =
                GeneralText("应用连接", "ऐप कनेक्शन", "Conexiones de aplicaciones", "Connexions aux applications"),
            ["Local AI control (MCP)"] =
                GeneralText("本机 AI 控制 (MCP)", "स्थानीय AI नियंत्रण (MCP)", "Control de IA local (MCP)", "Contrôle par IA locale (MCP)"),
            ["Let local AI tools read sensors and adjust modes, fans and display settings."] =
                GeneralText("允许本机 AI 工具读取传感器，调整档位、风扇和显示设置。", "स्थानीय AI टूल को सेंसर पढ़ने और मोड, पंखे व डिस्प्ले बदलने दें।", "Permitir que la IA local lea sensores y ajuste modos, ventiladores y pantalla.", "Autoriser l’IA locale à lire les capteurs et à régler les modes, les ventilateurs et l’affichage."),
            ["Could not read the window settings. Reopen this page to retry."] =
                GeneralText("无法读取窗口设置，请重新打开此页。", "विंडो सेटिंग नहीं पढ़ सके। यह पेज फिर खोलें।", "No se pudo leer la configuración. Vuelve a abrir esta página.", "Impossible de lire les paramètres de la fenêtre. Rouvrez cette page."),
            ["Could not verify startup settings."] =
                GeneralText("无法确认开机启动状态。", "स्टार्टअप सेटिंग की पुष्टि नहीं हो सकी।", "No se pudo comprobar la configuración de inicio.", "Impossible de vérifier les paramètres de démarrage."),
            ["Language changed for this session only. Could not save the choice."] =
                GeneralText("语言已切换，但未能保存，重启后将恢复原语言。", "भाषा सिर्फ़ इस सत्र के लिए बदली है। चुनाव सहेजा नहीं जा सका।", "El idioma solo cambió para esta sesión. No se pudo guardar.", "La langue a changé pour cette session uniquement. Échec de l’enregistrement."),
            ["Windows could not change the startup task. Check your permissions."] =
                GeneralText("Windows 无法修改启动任务，请检查权限。", "Windows स्टार्टअप कार्य नहीं बदल सका। अपनी अनुमतियाँ जाँचें।", "Windows no pudo cambiar la tarea de inicio. Comprueba tus permisos.", "Windows n’a pas pu modifier la tâche de démarrage. Vérifiez vos autorisations."),
            ["Windows changed the startup task, but Performix could not save your choice."] =
                GeneralText("Windows 已更改启动任务，但 Performix 未能保存此选择。", "Windows ने स्टार्टअप कार्य बदल दिया, पर Performix आपका चुनाव नहीं सहेज सका।", "Windows cambió la tarea de inicio, pero Performix no pudo guardar tu elección.", "Windows a modifié la tâche de démarrage, mais Performix n’a pas pu enregistrer votre choix."),
            ["Could not save the setting. The previous value was restored."] =
                GeneralText("保存失败，已恢复之前的设置。", "सेटिंग सहेजी नहीं जा सकी। पिछला मान बहाल कर दिया गया है।", "No se pudo guardar. Se restauró el valor anterior.", "Échec de l’enregistrement. La valeur précédente a été rétablie."),
            ["Could not confirm the change. Reopen the panel to check."] =
                GeneralText("无法确认修改结果，请重新打开面板检查。", "बदलाव की पुष्टि नहीं हो सकी। जाँचने के लिए पैनल फिर खोलें।", "No se pudo confirmar el cambio. Vuelve a abrir el panel para comprobarlo.", "Impossible de confirmer la modification. Rouvrez le panneau pour vérifier."),
            ["Could not change local AI control. Check the connection and try again."] =
                GeneralText("无法更改本机 AI 控制，请检查连接后重试。", "स्थानीय AI नियंत्रण नहीं बदल सका। कनेक्शन जाँचकर फिर कोशिश करें।", "No se pudo cambiar el control de IA local. Comprueba la conexión y vuelve a intentarlo.", "Impossible de modifier le contrôle par IA locale. Vérifiez la connexion et réessayez."),
            ["Local AI control differs from the saved setting. The switch shows its current state."] =
                GeneralText("本机 AI 控制的运行状态与已保存的设置不一致，开关显示的是当前状态。", "स्थानीय AI नियंत्रण सहेजी गई सेटिंग से अलग है। स्विच मौजूदा स्थिति दिखाता है।", "El control de IA local difiere de la opción guardada. El interruptor muestra su estado actual.", "Le contrôle par IA locale diffère du réglage enregistré. L’interrupteur indique l’état actuel."),
            ["Local AI control changed for this session only. Check it again after restart."] =
                GeneralText("本机 AI 控制仅在本次运行中更改，重启后请再次检查。", "स्थानीय AI नियंत्रण सिर्फ़ इस सत्र के लिए बदला है। फिर शुरू करने पर जाँचें।", "El control de IA local solo cambió para esta sesión. Compruébalo al reiniciar.", "Le contrôle par IA locale a changé pour cette session uniquement. Vérifiez-le au redémarrage."),

            ["Power and battery"] =
                GeneralText("电源与电池", "पावर और बैटरी", "Energía y batería", "Alimentation et batterie"),
            ["Schedules cleared. An older backup had no confirmed power plan and was kept without applying it."] =
                GeneralText("已清除调度设置。旧备份无法确认所属电源计划，已保留且未应用。", "शेड्यूल हटा दिए गए। पुराना बैकअप किस पावर प्लान का था, यह पता नहीं चला। उसे बिना लागू किए रखा गया है।", "Se borraron los ajustes. La copia anterior se conservó sin aplicarla porque no se pudo identificar su plan de energía.", "Réglages effacés. L’ancienne sauvegarde a été conservée sans être appliquée car son mode d’alimentation reste inconnu."),
            ["The maximum processor state cannot be lower than the power plan minimum."] =
                GeneralText("最大处理器状态不能低于电源计划设定的最小值。", "प्रोसेसर की अधिकतम स्थिति पावर प्लान के न्यूनतम मान से कम नहीं हो सकती।", "El estado máximo del procesador no puede ser inferior al mínimo del plan de energía.", "L’état maximal du processeur ne peut pas être inférieur au minimum du mode d’alimentation."),
            ["Could not read the minimum processor state for the selected power plan."] =
                GeneralText("无法读取所选电源计划的最小处理器状态。", "चुने गए पावर प्लान की न्यूनतम प्रोसेसर स्थिति पढ़ी नहीं जा सकी।", "No se pudo leer el estado mínimo del procesador del plan seleccionado.", "Impossible de lire l’état minimal du processeur pour le mode d’alimentation sélectionné."),
            ["Automatic mode switching"] =
                GeneralText("自动切换档位", "मोड अपने आप बदलें", "Cambio automático de modo", "Changement automatique de mode"),
            ["Unknown"] =
                GeneralText("未知", "अज्ञात", "Desconocido", "Inconnu"),
            ["Modes switch when you plug in or unplug. Changes for the current power source apply immediately."] =
                GeneralText("插拔电源时自动切换档位。修改当前供电方式的档位会立即生效。", "चार्जर लगाने या हटाने पर मोड बदलता है। मौजूदा पावर स्रोत के बदलाव तुरंत लागू होते हैं।", "El modo cambia al conectar o desconectar el cargador. Los cambios de la fuente actual se aplican al instante.", "Le mode change au branchement ou au débranchement. Le mode de l’alimentation actuelle s’applique immédiatement."),
            ["Windows energy saver"] =
                GeneralText("Windows 节能模式", "Windows ऊर्जा सेवर", "Ahorro de energía de Windows", "Économiseur d’énergie Windows"),
            ["Turn on automatically while on battery."] =
                GeneralText("使用电池时自动开启。", "बैटरी पर अपने आप चालू करें।", "Activar automáticamente al usar la batería.", "Activer automatiquement sur batterie."),
            ["Windows power plans"] =
                GeneralText("Windows 电源计划", "Windows पावर प्लान", "Planes de energía de Windows", "Modes de gestion de l’alimentation Windows"),
            ["Target · {0} → {1}"] =
                GeneralText("当前目标 · {0} → {1}", "लक्ष्य · {0} → {1}", "Objetivo · {0} → {1}", "Cible · {0} → {1}"),
            ["Current mode unavailable."] =
                GeneralText("无法获取当前档位。", "मौजूदा मोड उपलब्ध नहीं है।", "Modo actual no disponible.", "Mode actuel indisponible."),
            ["Power saver"] =
                GeneralText("节能", "ऊर्जा बचत", "Economizador", "Économie d’énergie"),
            ["Windows balanced"] =
                GeneralText("平衡", "संतुलित", "Equilibrado", "Utilisation normale"),
            ["High performance"] =
                GeneralText("高性能", "उच्च प्रदर्शन", "Alto rendimiento", "Performances élevées"),
            ["Ultimate performance"] =
                GeneralText("卓越性能", "सर्वोच्च प्रदर्शन", "Máximo rendimiento", "Performances optimales"),
            ["Performance and Beast select an existing Ultimate performance plan with a 100% minimum processor state on AC. The battery setting stays as configured. Neither value is changed."] =
                GeneralText("性能和狂暴选用已有的卓越性能计划。接电时最小处理器状态为 100%，电池沿用计划设置。切换档位时不会改写这两个值。", "प्रदर्शन और बीस्ट मौजूदा सर्वोच्च प्रदर्शन प्लान चुनते हैं जिसमें बिजली से जुड़े होने पर प्रोसेसर की न्यूनतम स्थिति 100% है। बैटरी के लिए प्लान की अपनी सेटिंग लागू होती है। दोनों मान नहीं बदले जाते।", "Rendimiento y Bestia seleccionan un plan de máximo rendimiento existente con un estado mínimo del procesador del 100 % al enchufar el equipo. Se conserva el ajuste de batería del plan. Ningún valor se modifica.", "Performance et Bête sélectionnent un mode Performances optimales existant avec un état minimal du processeur de 100 % sur secteur. Le réglage sur batterie est conservé. Aucune de ces valeurs n’est modifiée."),
            ["Battery and charging"] =
                GeneralText("电池与充电", "बैटरी और चार्जिंग", "Batería y carga", "Batterie et charge"),
            ["Limit charging to 80%"] =
                GeneralText("充电限制为 80%", "चार्जिंग 80% तक सीमित रखें", "Limitar la carga al 80 %", "Limiter la charge à 80 %"),
            ["Charging limit"] =
                GeneralText("充电上限", "चार्जिंग सीमा", "Límite de carga", "Limite de charge"),
            ["Charging stops at 80% to reduce battery wear."] =
                GeneralText("充至 80% 停止，减少电池损耗。", "बैटरी का घिसाव घटाने के लिए चार्जिंग 80% पर रुकती है।", "La carga se detiene al 80 % para reducir el desgaste.", "La charge s’arrête à 80 % pour limiter l’usure de la batterie."),
            ["The battery can charge to 100%."] =
                GeneralText("当前可充至 100%。", "बैटरी 100% तक चार्ज हो सकती है।", "La batería puede cargarse al 100 %.", "La batterie peut se charger jusqu’à 100 %."),
            ["Could not change the charging limit. Try again."] =
                GeneralText("无法更改充电上限，请重试。", "चार्जिंग सीमा नहीं बदली जा सकी। फिर कोशिश करें।", "No se pudo cambiar el límite de carga. Vuelve a intentarlo.", "Impossible de modifier la limite de charge. Réessayez."),
            ["USB charging while off"] =
                GeneralText("关机时 USB 供电", "बंद होने पर USB चार्जिंग", "Carga USB con el equipo apagado", "Alimentation USB à l’arrêt"),
            ["Stop powering USB devices when the laptop battery reaches this level."] =
                GeneralText("笔记本剩余电量降至所选值时，停止为 USB 设备供电。", "लैपटॉप की बैटरी इस स्तर पर आने पर USB डिवाइस को बिजली देना बंद करें।", "Dejar de alimentar los dispositivos USB cuando la batería del portátil baje a este nivel.", "Couper l’alimentation USB lorsque la batterie de l’ordinateur atteint ce seuil."),
            ["USB charging: N/A."] =
                GeneralText("无法确认 USB 供电设置，请重试。", "USB चार्जिंग सेटिंग की पुष्टि नहीं हो सकी। फिर कोशिश करें।", "No se pudo comprobar la carga USB. Vuelve a intentarlo.", "Impossible de vérifier l’alimentation USB. Réessayez.")
        };

    private static Dictionary<string, string> GeneralText(string zh, string hi, string es, string fr) =>
        new(StringComparer.Ordinal)
        {
            ["zh-CN"] = zh, ["hi-IN"] = hi, ["es-ES"] = es, ["fr-FR"] = fr
        };
}
