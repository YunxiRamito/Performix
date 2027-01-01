using System;
using System.Collections.Generic;

namespace PreySense.Frontend.Services
{
    public static partial class LocalizationService
    {
        internal static readonly Dictionary<string, Dictionary<string, string>> OverlayPageStrings =
            new(StringComparer.Ordinal)
            {
                ["Enable overlay"] =
                    OverlayText("启用浮窗", "ओवरले चालू करें", "Activar superposición", "Activer la superposition"),
                ["Hardware readings refresh every second."] =
                    OverlayText("硬件指标每秒刷新一次。", "हार्डवेयर के आँकड़े हर सेकंड अपडेट होते हैं।", "Los datos de hardware se actualizan cada segundo.", "Les mesures sont actualisées chaque seconde."),
                ["Appearance and position"] =
                    OverlayText("外观与位置", "दिखावट और स्थिति", "Apariencia y posición", "Apparence et position"),
                ["Overlay theme"] =
                    OverlayText("浮窗主题", "ओवरले की थीम", "Tema de la superposición", "Thème de la superposition"),
                ["Changing the theme resets both opacity levels to 100%."] =
                    OverlayText("切换主题会把背景和文字的不透明度重置为 100%。", "थीम बदलने पर दोनों अपारदर्शिता स्तर फिर से 100% हो जाते हैं।", "Al cambiar de tema, ambos niveles de opacidad vuelven al 100 %.", "Changer de thème rétablit les deux opacités à 100 %."),
                ["Overlay size"] =
                    OverlayText("浮窗缩放", "ओवरले का आकार", "Tamaño de la superposición", "Taille de la superposition"),
                ["Metric columns"] =
                    OverlayText("指标栏", "मेट्रिक कॉलम", "Columnas de métricas", "Colonnes de mesures"),
                ["Metric columns ({0})"] =
                    OverlayText("指标栏（{0}）", "मेट्रिक कॉलम ({0})", "Columnas de métricas ({0})", "Colonnes de mesures ({0})"),
                ["Choose CPU and GPU readings and graphs."] =
                    OverlayText("选择要显示的 CPU、GPU 指标和曲线。", "CPU और GPU के आँकड़े और ग्राफ़ चुनें।", "Elige las lecturas y gráficas de CPU y GPU.", "Choisissez les mesures et les graphiques du CPU et du GPU."),
                ["Choose None to hide a reading."] =
                    OverlayText("选择“无”可隐藏单项指标。", "किसी आँकड़े को छिपाने के लिए “कोई नहीं” चुनें।", "Elige «Ninguno» para ocultar una lectura.", "Choisissez « Aucun » pour masquer une mesure."),
                ["Add column"] =
                    OverlayText("添加指标栏", "कॉलम जोड़ें", "Añadir columna", "Ajouter une colonne"),
                ["Add a column to show hardware readings."] =
                    OverlayText("添加指标栏后即可选择要显示的硬件数据。", "हार्डवेयर के आँकड़े दिखाने के लिए एक कॉलम जोड़ें।", "Añade una columna para mostrar datos del hardware.", "Ajoutez une colonne pour afficher les mesures du matériel."),
                ["Column {0}"] =
                    OverlayText("第 {0} 栏", "कॉलम {0}", "Columna {0}", "Colonne {0}"),
                ["Graph"] =
                    OverlayText("曲线", "ग्राफ़", "Gráfica", "Graphique"),
                ["Show a graph for column {0}"] =
                    OverlayText("显示第 {0} 栏的变化曲线", "कॉलम {0} का ग्राफ़ दिखाएँ", "Mostrar la gráfica de la columna {0}", "Afficher le graphique de la colonne {0}"),
                ["Remove"] =
                    OverlayText("移除", "हटाएँ", "Quitar", "Retirer"),
                ["Remove column {0} and its readings"] =
                    OverlayText("移除第 {0} 栏及其中的指标", "कॉलम {0} और उसके आँकड़े हटाएँ", "Quitar la columna {0} y sus lecturas", "Retirer la colonne {0} et ses mesures"),
                ["{0} reading for column {1}"] =
                    OverlayText("第 {1} 栏的 {0} 指标", "कॉलम {1} के लिए {0} की रीडिंग", "Lectura de {0} de la columna {1}", "Mesure du {0} de la colonne {1}"),
                ["The overlay settings could not be applied. See the log for details."] =
                    OverlayText("无法应用浮窗设置，详情请查看日志。", "ओवरले सेटिंग लागू नहीं हो सकी। विवरण के लिए लॉग देखें।", "No se pudieron aplicar los ajustes. Consulta el registro.", "Impossible d’appliquer les paramètres de la superposition. Consultez le journal."),
            };

        private static Dictionary<string, string> OverlayText(string zh, string hi, string es, string fr)
            => new(StringComparer.Ordinal)
            {
                ["zh-CN"] = zh,
                ["hi-IN"] = hi,
                ["es-ES"] = es,
                ["fr-FR"] = fr,
            };
    }
}
