using System;
using System.Collections.Generic;

namespace PreySense.Frontend.Services
{
    public static partial class LocalizationService
    {
        internal static readonly Dictionary<string, Dictionary<string, string>> PersonalizePageStrings =
            new(StringComparer.Ordinal)
            {
                ["Appearance mode"] =
                    PersonalizeText("外观模式", "दिखावट", "Apariencia", "Apparence"),
                ["Follow system"] =
                    PersonalizeText("跟随系统", "सिस्टम के अनुसार", "Usar el sistema", "Selon le système"),
                ["Dark surfaces, the default look."] =
                    PersonalizeText("使用默认的深色主题。", "डिफ़ॉल्ट गहरी थीम इस्तेमाल करें।", "Usar el tema oscuro predeterminado.", "Utiliser le thème sombre par défaut."),
                ["Light surfaces for a bright room."] =
                    PersonalizeText("光线明亮时可使用浅色主题。", "तेज़ रोशनी में हल्की थीम इस्तेमाल करें।", "Usar el tema claro en ambientes luminosos.", "Utiliser le thème clair dans les pièces lumineuses."),
                ["Matches the Windows light / dark setting and follows it while Performix runs."] =
                    PersonalizeText("随 Windows 自动切换深色和浅色。", "Windows के अनुसार हल्की या गहरी थीम अपने आप चुनें।", "Cambiar entre claro y oscuro según Windows.", "Suivre le thème clair ou sombre de Windows."),
                ["Selected"] =
                    PersonalizeText("已选择", "चुना गया", "Seleccionado", "Sélectionné"),
                ["Accent colour"] =
                    PersonalizeText("强调色", "प्रमुख रंग", "Color de énfasis", "Couleur d’accentuation"),
                ["Default blue"] =
                    PersonalizeText("默认蓝色", "डिफ़ॉल्ट नीला", "Azul predeterminado", "Bleu par défaut"),
                ["Open the colour palette."] =
                    PersonalizeText("打开调色板", "रंग पैलेट खोलें", "Abrir la paleta de colores", "Ouvrir la palette de couleurs"),
                ["Pick an accent colour."] =
                    PersonalizeText("选择强调色", "प्रमुख रंग चुनें", "Elegir color de énfasis", "Choisir une couleur d’accentuation"),
                ["Hex colour code"] =
                    PersonalizeText("十六进制颜色代码", "हेक्स रंग कोड", "Código de color hexadecimal", "Code couleur hexadécimal"),
                ["Preset colours"] =
                    PersonalizeText("预设颜色", "पहले से तय रंग", "Colores predefinidos", "Couleurs prédéfinies"),
                ["Blue"] =
                    PersonalizeText("蓝色", "नीला", "Azul", "Bleu"),
                ["Violet"] =
                    PersonalizeText("紫色", "बैंगनी", "Violeta", "Violet"),
                ["Pink"] =
                    PersonalizeText("粉色", "गुलाबी", "Rosa", "Rose"),
                ["Red"] =
                    PersonalizeText("红色", "लाल", "Rojo", "Rouge"),
                ["Amber"] =
                    PersonalizeText("琥珀色", "अंबर", "Ámbar", "Ambre"),
                ["Green"] =
                    PersonalizeText("绿色", "हरा", "Verde", "Vert"),
                ["Teal"] =
                    PersonalizeText("青绿色", "नीला हरा", "Verde azulado", "Bleu canard"),
                ["Slate"] =
                    PersonalizeText("蓝灰色", "स्लेटी", "Gris pizarra", "Gris ardoise"),
                ["Window background"] =
                    PersonalizeText("窗口背景", "विंडो की पृष्ठभूमि", "Fondo de ventana", "Arrière-plan de la fenêtre"),
                ["Mica"] =
                    PersonalizeText("云母", "माइका", "Mica", "Mica"),
                ["Acrylic"] =
                    PersonalizeText("亚克力", "एक्रिलिक", "Acrílico", "Acrylique"),
                ["Solid"] =
                    PersonalizeText("纯色", "एक रंग", "Color sólido", "Couleur unie"),
                ["Window corners"] =
                    PersonalizeText("窗口边角", "विंडो के कोने", "Esquinas", "Angles de la fenêtre"),
                ["Rounded"] =
                    PersonalizeText("圆角", "गोल", "Redondas", "Arrondis"),
                ["Square"] =
                    PersonalizeText("直角", "चौकोर", "Rectas", "Droits"),
                ["Home panel"] =
                    PersonalizeText("主页显示内容", "होम पैनल", "Panel de inicio", "Panneau d’accueil"),
                ["CPU and GPU status"] =
                    PersonalizeText("处理器和显卡状态", "CPU और GPU की स्थिति", "Estado de CPU y GPU", "État du processeur et du GPU"),
                ["Temperature"] =
                    PersonalizeText("温度", "तापमान", "Temperatura", "Température"),
                ["Usage"] =
                    PersonalizeText("占用", "उपयोग", "Uso", "Utilisation"),
                ["Frequency"] =
                    PersonalizeText("频率", "आवृत्ति", "Frecuencia", "Fréquence"),
                ["Fan speed"] =
                    PersonalizeText("风扇转速", "पंखे की गति", "Velocidad del ventilador", "Vitesse du ventilateur"),
                ["Select a reading to show the status bar."] =
                    PersonalizeText("至少选一项，主页才会显示状态栏。", "स्थिति पट्टी दिखाने के लिए कम से कम एक मान चुनें।", "Elige al menos una lectura para mostrar la barra de estado.", "Sélectionnez au moins une mesure pour afficher la barre d’état."),
                ["GPU mode controls"] =
                    PersonalizeText("显卡模式切换", "GPU मोड बदलें", "Cambio de modo de GPU", "Sélecteur de mode du GPU"),
                ["Refresh rate controls"] =
                    PersonalizeText("刷新率切换", "रिफ़्रेश दर बदलें", "Cambio de frecuencia de actualización", "Sélecteur de fréquence de rafraîchissement"),
                ["Tool shortcuts"] =
                    PersonalizeText("工具快捷入口", "टूल के शॉर्टकट", "Accesos a herramientas", "Raccourcis des outils"),
                ["Lighting, overlay, fans and tuning"] =
                    PersonalizeText("灯光、浮窗、风扇和性能调校", "लाइटिंग, ओवरले, पंखे और ट्यूनिंग", "Iluminación, superposición, ventiladores y ajustes", "Éclairage, superposition, ventilateurs et réglages"),
                ["The backdrop behind the window. Mica and acrylic need a supported GPU driver; unsupported entries are greyed out and Performix falls back to a solid colour."] =
                    PersonalizeText("系统不支持的背景选项会灰显，窗口将使用纯色。", "असमर्थित विकल्प बंद रहते हैं और विंडो में एक रंग दिखता है।", "Las opciones no compatibles se desactivan y se usa un color sólido.", "Les options non prises en charge sont grisées et le fond est uni."),
                ["Mica is not available on this system, so the window uses a solid colour."] =
                    PersonalizeText("此系统不支持云母效果，窗口将使用纯色。", "इस सिस्टम पर माइका उपलब्ध नहीं है। विंडो में एक रंग दिखेगा।", "Este sistema no admite Mica. Se usará un color sólido.", "Mica est indisponible sur ce système. Le fond sera uni."),
                ["Acrylic is not available on this system, so the window uses a solid colour."] =
                    PersonalizeText("此系统不支持亚克力效果，窗口将使用纯色。", "इस सिस्टम पर एक्रिलिक उपलब्ध नहीं है। विंडो में एक रंग दिखेगा।", "Este sistema no admite el efecto acrílico. Se usará un color sólido.", "L’effet acrylique est indisponible sur ce système. Le fond sera uni."),
                ["Neither Mica nor acrylic is available on this system: the window uses a solid colour."] =
                    PersonalizeText("此系统不支持云母和亚克力效果，窗口将使用纯色。", "इस सिस्टम पर माइका और एक्रिलिक उपलब्ध नहीं हैं। विंडो में एक रंग दिखेगा।", "Este sistema no admite Mica ni el efecto acrílico. Se usará un color sólido.", "Les effets Mica et acrylique sont indisponibles sur ce système. Le fond sera uni."),
            };

        private static Dictionary<string, string> PersonalizeText(string zh, string hi, string es, string fr)
            => new(StringComparer.Ordinal)
            {
                ["zh-CN"] = zh,
                ["hi-IN"] = hi,
                ["es-ES"] = es,
                ["fr-FR"] = fr,
            };
    }
}
