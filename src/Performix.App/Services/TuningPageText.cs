using System;
using System.Collections.Generic;

namespace PreySense.Frontend.Services;

public static partial class LocalizationService
{
    internal static readonly Dictionary<string, Dictionary<string, string>> TuningPageStrings = new(StringComparer.Ordinal)
    {
        ["On AC, cap Performance at 44× and Beast at 46×. Unplugging or quitting normally leaves a 42× cap. Power and voltage stay unchanged."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "接电时，性能档上限 44×、狂暴档 46×。拔电或正常退出后保留 42× 上限。功耗和电压设置不变。",
            ["hi-IN"] = "बिजली से जुड़े होने पर परफ़ॉर्मेंस 44× और बीस्ट 46× तक सीमित हैं। प्लग हटाने या सामान्य रूप से बाहर निकलने पर सीमा 42× रहती है। पावर और वोल्टेज नहीं बदलते।",
            ["es-ES"] = "Con corriente, el límite es 44× en Rendimiento y 46× en Bestia. Al desconectar o salir normalmente, queda en 42×. La potencia y el voltaje no cambian.",
            ["fr-FR"] = "Sur secteur, la limite est de 44× en mode Performance et de 46× en mode Bête. Débrancher ou quitter normalement laisse la limite à 42×. Puissance et tension inchangées."
        },
        ["Apply 44× only"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "仅应用 44×",
            ["hi-IN"] = "केवल 44× लागू करें",
            ["es-ES"] = "Solo 44×",
            ["fr-FR"] = "44× uniquement"
        },
        ["Stop ratio tuning"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "停用倍频调校",
            ["hi-IN"] = "गुणक समायोजन बंद करें",
            ["es-ES"] = "Desactivar ajuste",
            ["fr-FR"] = "Arrêter le réglage"
        },
        ["Apply all settings via XTU"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "通过 XTU 应用全部参数",
            ["hi-IN"] = "XTU से सभी सेटिंग लागू करें",
            ["es-ES"] = "Aplicar todo con XTU",
            ["fr-FR"] = "Tout appliquer avec XTU"
        },
        ["On AC, restore the original ratio table. On battery, keep the 42× cap."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "接电时恢复启用前的倍频表，使用电池时保留 42× 上限。",
            ["hi-IN"] = "बिजली से जुड़े होने पर मूल गुणक तालिका बहाल होगी। बैटरी पर 42× की सीमा रहेगी।",
            ["es-ES"] = "Con corriente se restaura la tabla original. Con batería se mantiene el límite de 42×.",
            ["fr-FR"] = "Sur secteur, les multiplicateurs initiaux sont rétablis. Sur batterie, la limite reste à 42×."
        },
        ["Save or revert your other edits first."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "请先保存或撤销其他未保存的参数，再单独应用 44×。",
            ["hi-IN"] = "पहले अपने दूसरे बदलाव सहेजें या वापस लें।",
            ["es-ES"] = "Primero guarda o deshaz los otros cambios.",
            ["fr-FR"] = "Enregistrez ou annulez d’abord les autres modifications."
        },
        ["Save 44× for Performance. Other AC modes use the original table. Enable again after restarting Performix."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "将为性能档保存 44×。接电时，均衡、静音和节能档沿用启用前的倍频表。重启 Performix 后需手动启用。",
            ["hi-IN"] = "परफ़ॉर्मेंस के लिए 44× सहेजें। अन्य मोड में बिजली से जुड़े होने पर मूल तालिका चलेगी। Performix फिर खोलने पर इसे दोबारा चालू करें।",
            ["es-ES"] = "Se guardará 44× para Rendimiento. Los demás modos con corriente usan la tabla original. Vuelve a activarlo al reiniciar Performix.",
            ["fr-FR"] = "Enregistre 44× pour le mode Performance. Les autres modes sur secteur utilisent la table initiale. Réactivez ce réglage après le redémarrage de Performix."
        },
        ["Stop XTU tuning in all modes to use ratio tuning."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "请先停用各档的 XTU 调校，再单独调节倍频。",
            ["hi-IN"] = "पहले सभी मोड में XTU समायोजन बंद करें।",
            ["es-ES"] = "Desactiva el ajuste XTU en todos los modos antes de ajustar el multiplicador.",
            ["fr-FR"] = "Désactivez le réglage XTU dans tous les modes avant d’ajuster le multiplicateur."
        },
        ["Ratio tuning on · Last verified cap {0}×"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "倍频调校已启用 · 上次核实的上限为 {0}×",
            ["hi-IN"] = "गुणक समायोजन चालू · पिछली सत्यापित सीमा {0}×",
            ["es-ES"] = "Ajuste activo · Último límite verificado de {0}×",
            ["fr-FR"] = "Réglage actif · Dernière limite vérifiée à {0}×"
        },
        ["Ratio tuning on · Awaiting hardware verification"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "倍频调校已启用 · 等待硬件回读",
            ["hi-IN"] = "गुणक समायोजन चालू · हार्डवेयर की पुष्टि बाकी",
            ["es-ES"] = "Ajuste activo · Pendiente de verificación",
            ["fr-FR"] = "Réglage actif · Vérification matérielle en attente"
        },
        ["Could not check other tuning apps. Only reading and saving are available."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "无法确认其他调校工具的状态，暂时只能读取和保存。",
            ["hi-IN"] = "दूसरे ट्यूनिंग ऐप की जाँच नहीं हो सकी। केवल पढ़ना और सहेजना उपलब्ध है।",
            ["es-ES"] = "No se pudo comprobar si hay otras herramientas de ajuste. Solo puedes leer y guardar.",
            ["fr-FR"] = "Impossible de vérifier les autres outils de réglage. Seules la lecture et la sauvegarde sont disponibles."
        },
        ["Save only"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "仅保存",
            ["hi-IN"] = "केवल सहेजें",
            ["es-ES"] = "Solo guardar",
            ["fr-FR"] = "Enregistrer uniquement"
        },
        ["Save the preset for this mode without changing current CPU settings."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "只保存这个档位的预设，当前 CPU 参数保持不变。更改预设后，需要重新应用才能随档位切换。",
            ["hi-IN"] = "मौजूदा CPU सेटिंग बदले बिना इस मोड का प्रीसेट सहेजें।",
            ["es-ES"] = "Guarda este ajuste para el modo sin cambiar la configuración actual de la CPU.",
            ["fr-FR"] = "Enregistrez le préréglage de ce mode sans modifier les paramètres actuels du processeur."
        },
        ["ThrottleStop or the XTU app is open. You can read settings and save presets. Close the other app before applying."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "检测到 ThrottleStop 或 XTU 界面，可读取参数和保存预设。退出其他调校工具后，重新读取即可刷新状态。",
            ["hi-IN"] = "ThrottleStop या XTU खुला है। मान पढ़ सकते हैं और प्रीसेट सहेज सकते हैं। लागू करने से पहले दूसरा ऐप बंद करें।",
            ["es-ES"] = "ThrottleStop o XTU está abierto. Puedes leer valores y guardar ajustes. Cierra la otra aplicación antes de aplicar.",
            ["fr-FR"] = "ThrottleStop ou XTU est ouvert. Vous pouvez lire et enregistrer les valeurs. Fermez l’autre application avant de les appliquer."
        },
        ["{0} mode · {1}"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "{0}档 · {1}",
            ["hi-IN"] = "{0} मोड · {1}",
            ["es-ES"] = "Modo {0} · {1}",
            ["fr-FR"] = "Mode {0} · {1}"
        },
        ["Editing · Apply to use these values"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "正在编辑，应用后才会生效",
            ["hi-IN"] = "संपादन जारी है · बदलाव लागू करने पर प्रभावी होंगे",
            ["es-ES"] = "En edición · Aplica los cambios para usarlos",
            ["fr-FR"] = "Modification en cours · Appliquez les valeurs pour les utiliser"
        },
        ["New preset not applied. Previous changes can still be restored."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "新预设未应用，仍可恢复之前的改动",
            ["hi-IN"] = "नया प्रीसेट लागू नहीं हुआ। पिछले बदलाव वापस लिए जा सकते हैं।",
            ["es-ES"] = "El nuevo ajuste no se ha aplicado. Puedes revertir los cambios anteriores.",
            ["fr-FR"] = "Nouveau préréglage non appliqué. Vous pouvez annuler les modifications précédentes."
        },
        ["CPU tuning off"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "CPU 调校未启用",
            ["hi-IN"] = "CPU ट्यूनिंग बंद है",
            ["es-ES"] = "Ajuste de CPU desactivado",
            ["fr-FR"] = "Réglage du processeur désactivé"
        },
        ["Retry CPU restore"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "重试恢复 CPU 参数",
            ["hi-IN"] = "CPU सेटिंग फिर बहाल करें",
            ["es-ES"] = "Reintentar restaurar la CPU",
            ["fr-FR"] = "Réessayer de restaurer le processeur"
        },
        ["Automatic tuning paused. Check current values before restoring."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "自动调校已暂停，请先读取当前值并核对。",
            ["hi-IN"] = "अपने आप ट्यूनिंग रोक दी गई है। बहाल करने से पहले मौजूदा मान जाँचें।",
            ["es-ES"] = "Ajuste automático en pausa. Comprueba los valores antes de restaurar.",
            ["fr-FR"] = "Réglage automatique suspendu. Vérifiez les valeurs avant la restauration."
        },
        ["Verified by Intel XTU"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "Intel XTU 回读一致",
            ["hi-IN"] = "Intel XTU से पुष्टि हुई",
            ["es-ES"] = "Verificado por Intel XTU",
            ["fr-FR"] = "Vérifié par Intel XTU"
        },
        ["Enabled, awaiting verification"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "已启用，待核对",
            ["hi-IN"] = "चालू है, पुष्टि बाकी है",
            ["es-ES"] = "Activado, pendiente de verificación",
            ["fr-FR"] = "Activé, en attente de vérification"
        },
        ["Restore only values changed by Performix. Keep changes made by other tools."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "仅恢复 Performix 本次改动的参数。其他工具或固件后来修改的值会保留。",
            ["hi-IN"] = "केवल Performix से बदले गए मान बहाल होंगे। अन्य ऐप के बदलाव बने रहेंगे।",
            ["es-ES"] = "Se restaurarán solo los valores modificados por Performix. Se conservarán los cambios de otras herramientas.",
            ["fr-FR"] = "Seules les valeurs modifiées par Performix seront restaurées. Les changements des autres outils seront conservés."
        },
        ["Switches immediately"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "切换档位立即生效",
            ["hi-IN"] = "मोड तुरंत बदलेगा",
            ["es-ES"] = "Cambio inmediato",
            ["fr-FR"] = "Changement immédiat"
        },
        ["Power and voltage"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "功耗与降压",
            ["hi-IN"] = "पावर और वोल्टेज",
            ["es-ES"] = "Potencia y voltaje",
            ["fr-FR"] = "Puissance et tension"
        },
        ["Monitor"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "诊断",
            ["hi-IN"] = "निगरानी",
            ["es-ES"] = "Monitor",
            ["fr-FR"] = "Suivi"
        },
        ["More"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "更多",
            ["hi-IN"] = "और",
            ["es-ES"] = "Más",
            ["fr-FR"] = "Plus"
        },
        ["Fans and advanced settings"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "风扇与高级设置",
            ["hi-IN"] = "फ़ैन और उन्नत सेटिंग",
            ["es-ES"] = "Ventiladores y ajustes avanzados",
            ["fr-FR"] = "Ventilateurs et paramètres avancés"
        },
        ["Plugged in"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "接电时",
            ["hi-IN"] = "प्लग इन",
            ["es-ES"] = "Con corriente",
            ["fr-FR"] = "Sur secteur"
        },
        ["On battery"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "使用电池时",
            ["hi-IN"] = "बैटरी पर",
            ["es-ES"] = "Con batería",
            ["fr-FR"] = "Sur batterie"
        },
        ["EPP · 0 performance – 100 efficiency"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "能效偏好 · 0 性能 – 100 节能",
            ["hi-IN"] = "EPP · 0 प्रदर्शन – 100 बचत",
            ["es-ES"] = "EPP · 0 rendimiento – 100 ahorro",
            ["fr-FR"] = "EPP · 0 performance – 100 économie"
        },
        ["Active CPU cores"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "活动核心比例",
            ["hi-IN"] = "सक्रिय CPU कोर",
            ["es-ES"] = "Núcleos activos de CPU",
            ["fr-FR"] = "Cœurs CPU actifs"
        },
        ["Minimum active cores (%)"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "最少活动核心 (%)",
            ["hi-IN"] = "न्यूनतम सक्रिय कोर (%)",
            ["es-ES"] = "Mínimo de núcleos activos (%)",
            ["fr-FR"] = "Minimum de cœurs actifs (%)"
        },
        ["Maximum active cores (%)"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "最多活动核心 (%)",
            ["hi-IN"] = "अधिकतम सक्रिय कोर (%)",
            ["es-ES"] = "Máximo de núcleos activos (%)",
            ["fr-FR"] = "Maximum de cœurs actifs (%)"
        },
        ["Limits the share of cores that can stay active. At 100%, Windows can use all cores."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "限制可同时工作的核心比例。设为 100% 时，Windows 可使用全部核心。",
            ["hi-IN"] = "एक साथ सक्रिय रह सकने वाले कोर का अनुपात तय करें। 100% पर Windows सभी कोर इस्तेमाल कर सकता है।",
            ["es-ES"] = "Limita el porcentaje de núcleos activos a la vez. Al 100 %, Windows puede usarlos todos.",
            ["fr-FR"] = "Limite la part de cœurs actifs en même temps. À 100 %, Windows peut tous les utiliser."
        },
        ["Maximum active cores must be at least the minimum."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "活动核心比例的上限不能低于下限。",
            ["hi-IN"] = "सक्रिय कोर का अधिकतम प्रतिशत न्यूनतम से कम नहीं हो सकता।",
            ["es-ES"] = "El máximo de núcleos activos debe ser igual o superior al mínimo.",
            ["fr-FR"] = "Le maximum de cœurs actifs doit être supérieur ou égal au minimum."
        },
        ["Changes pending for this power source."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "当前供电方式有未应用的更改。",
            ["hi-IN"] = "इस पावर स्रोत के बदलाव अभी लागू नहीं हुए हैं।",
            ["es-ES"] = "Hay cambios pendientes para esta fuente de alimentación.",
            ["fr-FR"] = "Des modifications sont en attente pour cette alimentation."
        },
        ["Try again"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "重试",
            ["hi-IN"] = "फिर प्रयास करें",
            ["es-ES"] = "Reintentar",
            ["fr-FR"] = "Réessayer"
        },
        ["Reset all modes"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "重置全部档位",
            ["hi-IN"] = "सभी मोड रीसेट करें",
            ["es-ES"] = "Restablecer todo",
            ["fr-FR"] = "Tout réinitialiser"
        },
        ["Reset CPU schedules for all modes?"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "重置全部档位的 CPU 调度？",
            ["hi-IN"] = "सभी मोड की CPU शेड्यूलिंग रीसेट करें?",
            ["es-ES"] = "¿Restablecer la programación de CPU de todos los modos?",
            ["fr-FR"] = "Réinitialiser la gestion CPU de tous les modes ?"
        },
        ["This clears saved CPU schedules and unsaved edits for all five modes on AC and battery. Recorded Windows settings will be restored. Voltage and GPU settings stay unchanged."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "将清除五个档位在接电和电池下的 CPU 调度配置及未应用的更改，并恢复此前记录的 Windows 设置。电压和 GPU 设置保持不变。",
            ["hi-IN"] = "पाँचों मोड में बिजली और बैटरी के लिए सहेजी गई CPU सेटिंग और लंबित बदलाव हटेंगे। पहले दर्ज की गई Windows सेटिंग बहाल होंगी। वोल्टेज और GPU सेटिंग नहीं बदलेंगी।",
            ["es-ES"] = "Se borrarán los ajustes de CPU guardados y los cambios pendientes de los cinco modos, tanto con corriente como con batería. Se restaurarán los ajustes registrados de Windows. El voltaje y la GPU no cambiarán.",
            ["fr-FR"] = "Les réglages CPU et les modifications en attente seront effacés pour les cinq modes, sur secteur et sur batterie. Les paramètres Windows enregistrés seront rétablis. La tension et le GPU resteront inchangés."
        },
        ["Restore GPU clocks for this mode?"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "恢复当前档位的 GPU 频率？",
            ["hi-IN"] = "इस मोड में GPU की आवृत्तियाँ बहाल करें?",
            ["es-ES"] = "¿Restaurar las frecuencias de la GPU de este modo?",
            ["fr-FR"] = "Rétablir les fréquences GPU de ce mode ?"
        },
        ["GPU offsets will return to 0 MHz. Only this mode’s saved GPU offsets will be cleared."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "GPU 核心和显存偏移将归零，仅清除当前档位保存的频率偏移。",
            ["hi-IN"] = "GPU ऑफ़सेट 0 MHz पर लौटेंगे। केवल इसी मोड के सहेजे गए GPU ऑफ़सेट हटेंगे।",
            ["es-ES"] = "Los ajustes de frecuencia de la GPU volverán a 0 MHz. Solo se borrarán los valores guardados de este modo.",
            ["fr-FR"] = "Les décalages GPU repasseront à 0 MHz. Seuls les décalages enregistrés pour ce mode seront effacés."
        },
        ["Legacy driver controls"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "旧版驱动调校",
            ["hi-IN"] = "पुराने ड्राइवर के नियंत्रण",
            ["es-ES"] = "Controles del controlador anterior",
            ["fr-FR"] = "Réglages de l’ancien pilote"
        },
        ["Enter a value from {0} to {1}."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "请输入 {0} 到 {1} 之间的数值。",
            ["hi-IN"] = "{0} से {1} के बीच कोई मान दर्ज करें।",
            ["es-ES"] = "Escribe un valor entre {0} y {1}.",
            ["fr-FR"] = "Saisissez une valeur comprise entre {0} et {1}."
        },
        ["Enter a whole number from {0} to {1}."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "请输入 {0} 到 {1} 之间的整数。",
            ["hi-IN"] = "{0} से {1} के बीच कोई पूर्णांक दर्ज करें।",
            ["es-ES"] = "Escribe un número entero entre {0} y {1}.",
            ["fr-FR"] = "Saisissez un nombre entier entre {0} et {1}."
        },
        ["The short power limit (PL2) must be at least PL1."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "短时功耗上限 PL2 不能低于长时功耗上限 PL1。",
            ["hi-IN"] = "कम अवधि की पावर सीमा PL2, PL1 से कम नहीं हो सकती।",
            ["es-ES"] = "El límite de corta duración (PL2) debe ser igual o superior a PL1.",
            ["fr-FR"] = "La limite de courte durée (PL2) doit être supérieure ou égale à PL1."
        },
        ["Stop CPU tuning for this mode?"] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "停用此档位的 CPU 调校？",
            ["hi-IN"] = "इस मोड के लिए CPU ट्यूनिंग बंद करें?",
            ["es-ES"] = "¿Desactivar el ajuste de CPU de este modo?",
            ["fr-FR"] = "Désactiver les réglages CPU de ce mode ?"
        },
        ["If this mode is active, the original CPU settings will be restored. Saved values stay available."] = new(StringComparer.Ordinal)
        {
            ["zh-CN"] = "当前档位正在接管时，将恢复接管前的 CPU 参数。已保存的配置会保留。",
            ["hi-IN"] = "अगर यह मोड सक्रिय है, तो मूल CPU सेटिंग बहाल होंगी। सहेजे गए मान उपलब्ध रहेंगे।",
            ["es-ES"] = "Si este modo está activo, se restaurarán los valores originales de la CPU. Los valores guardados seguirán disponibles.",
            ["fr-FR"] = "Si ce mode est actif, les paramètres CPU d’origine seront rétablis. Les valeurs enregistrées resteront disponibles."
        },
    };
}
