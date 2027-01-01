using System;
using System.Collections.Generic;

namespace PreySense.Frontend.Services;

public static partial class LocalizationService
{
    internal static readonly Dictionary<string, Dictionary<string, string>> UpdatePageStrings =
        new(StringComparer.Ordinal)
        {
            ["Stable release"] =
                UpdatePageText("稳定版", "स्थिर संस्करण", "Versión estable", "Version stable"),
            ["Alpha release"] =
                UpdatePageText("内测版", "अल्फ़ा संस्करण", "Versión alfa", "Version alpha"),
            ["Beta release"] =
                UpdatePageText("测试版", "बीटा संस्करण", "Versión beta", "Version bêta"),
            ["Current version"] =
                UpdatePageText("当前版本", "वर्तमान संस्करण", "Versión actual", "Version actuelle"),
            ["Local test build"] =
                UpdatePageText("本地测试版", "स्थानीय परीक्षण बिल्ड", "Prueba local", "Version de test locale"),
            ["Test build · updates disabled"] =
                UpdatePageText("测试版 · 更新已停用", "परीक्षण संस्करण · अपडेट बंद हैं", "Versión de prueba · Actualizaciones desactivadas", "Version de test · Mises à jour désactivées"),
            ["This test build does not download or install updates."] =
                UpdatePageText("测试版不会下载或安装更新。", "यह परीक्षण संस्करण अपडेट डाउनलोड या इंस्टॉल नहीं करता।", "Esta versión de prueba no descarga ni instala actualizaciones.", "Cette version de test ne télécharge ni n’installe de mises à jour."),
            ["No update check yet"] =
                UpdatePageText("尚未检查更新", "अपडेट अभी तक जाँचे नहीं गए", "Aún no se han buscado actualizaciones", "Aucune vérification pour le moment"),
            ["Checking…"] =
                UpdatePageText("正在检查更新…", "अपडेट जाँचे जा रहे हैं…", "Buscando actualizaciones…", "Recherche de mises à jour…"),
            ["Up to date"] =
                UpdatePageText("已是最新版本", "नवीनतम संस्करण इंस्टॉल है", "Tienes la última versión", "Vous disposez de la dernière version"),
            ["Needs manual install"] =
                UpdatePageText("需要手动安装", "मैन्युअल इंस्टॉलेशन ज़रूरी है", "Instalación manual necesaria", "Installation manuelle requise"),
            ["Update available"] =
                UpdatePageText("有新版本可用", "अपडेट उपलब्ध है", "Actualización disponible", "Mise à jour disponible"),
            ["Downloading…"] =
                UpdatePageText("正在下载更新…", "डाउनलोड हो रहा है…", "Descargando…", "Téléchargement…"),
            ["Verifying…"] =
                UpdatePageText("正在校验更新包…", "पैकेज जाँचा जा रहा है…", "Verificando el paquete…", "Vérification du paquet…"),
            ["Ready to install"] =
                UpdatePageText("已可安装", "इंस्टॉल करने के लिए तैयार", "Listo para instalar", "Prêt à installer"),
            ["No release yet"] =
                UpdatePageText("暂无已发布的版本", "अभी कोई संस्करण जारी नहीं हुआ", "Aún no hay versiones publicadas", "Aucune version publiée"),
            ["Update failed"] =
                UpdatePageText("更新失败", "अपडेट विफल", "Error de actualización", "Échec de la mise à jour"),
            ["Update source"] =
                UpdatePageText("更新来源", "अपडेट का स्रोत", "Origen de la actualización", "Source de la mise à jour"),
            ["Published"] =
                UpdatePageText("发布时间", "प्रकाशित", "Fecha de publicación", "Date de publication"),
            ["Update preferences"] =
                UpdatePageText("更新选项", "अपडेट की प्राथमिकताएँ", "Preferencias de actualización", "Préférences de mise à jour"),
            ["Automatic updates"] =
                UpdatePageText("自动更新", "अपने आप अपडेट करें", "Actualizaciones automáticas", "Mises à jour automatiques"),
            ["Check and download after startup. Performix restarts to install updates when you are idle."] =
                UpdatePageText("启动后自动检查并下载更新。电脑空闲时，Performix 会重启并安装更新。", "शुरू होने पर अपडेट जाँचें और डाउनलोड करें। कंप्यूटर खाली होने पर Performix फिर शुरू होकर अपडेट इंस्टॉल करेगा।", "Buscar y descargar al iniciar. Cuando el equipo esté inactivo, Performix se reiniciará para instalar la actualización.", "Rechercher et télécharger les mises à jour au démarrage. Performix redémarre pour les installer lorsque le PC est inactif."),
            ["Only check for updates when you select Check for updates."] =
                UpdatePageText("仅在你点击“检查更新”时联网检查。", "सिर्फ़ “अपडेट जाँचें” चुनने पर जाँचें।", "Solo se buscarán actualizaciones al seleccionar «Buscar actualizaciones».", "Recherche uniquement lorsque vous sélectionnez « Rechercher des mises à jour »."),
            ["Could not save the automatic update setting. The previous choice is still in effect."] =
                UpdatePageText("无法保存自动更新设置，已恢复之前的选项。", "अपने आप अपडेट करने की सेटिंग सहेजी नहीं गई। पिछली सेटिंग लागू रहेगी।", "No se pudo guardar la preferencia. Se mantiene la opción anterior.", "Impossible d’enregistrer ce réglage. Le choix précédent reste en vigueur."),
            ["Update notes"] =
                UpdatePageText("更新说明", "अपडेट की जानकारी", "Novedades", "Notes de version"),
            ["Check for updates"] =
                UpdatePageText("检查更新", "अपडेट जाँचें", "Buscar actualizaciones", "Rechercher des mises à jour"),
            ["Check again"] =
                UpdatePageText("重新检查", "फिर जाँचें", "Volver a buscar", "Vérifier à nouveau"),
            ["Download and install"] =
                UpdatePageText("下载并安装", "डाउनलोड और इंस्टॉल करें", "Descargar e instalar", "Télécharger et installer"),
            ["Download and install {0}"] =
                UpdatePageText("下载并安装 {0}", "{0} डाउनलोड और इंस्टॉल करें", "Descargar e instalar {0}", "Télécharger et installer {0}"),
            ["Preparing to install…"] =
                UpdatePageText("准备安装…", "इंस्टॉलेशन की तैयारी…", "Preparando la instalación…", "Préparation de l’installation…"),
            ["Cancel"] =
                UpdatePageText("取消", "रद्द करें", "Cancelar", "Annuler"),
            ["Retry"] =
                UpdatePageText("重试", "फिर कोशिश करें", "Reintentar", "Réessayer"),
            ["Switch source and retry"] =
                UpdatePageText("换源重试", "स्रोत बदलकर फिर कोशिश करें", "Cambiar de origen y reintentar", "Changer de source et réessayer"),
            ["New version {0}"] =
                UpdatePageText("新版本 {0}", "नया संस्करण {0}", "Nueva versión {0}", "Nouvelle version {0}"),
            ["New version {0} · {1}"] =
                UpdatePageText("新版本 {0} · {1}", "नया संस्करण {0} · {1}", "Nueva versión {0} · {1}", "Nouvelle version {0} · {1}"),
            ["Download progress"] =
                UpdatePageText("下载进度", "डाउनलोड की प्रगति", "Progreso de descarga", "Progression du téléchargement"),
            ["{0} downloaded (total size unknown)"] =
                UpdatePageText("已下载 {0}，总大小未知", "{0} डाउनलोड हुआ (कुल आकार अज्ञात)", "{0} descargados (tamaño total desconocido)", "{0} téléchargés (taille totale inconnue)"),
            ["{0} / {1} · {2} · {3} left"] =
                UpdatePageText("{0} / {1} · {2} · 剩余 {3}", "{0} / {1} · {2} · {3} शेष", "{0} / {1} · {2} · Faltan {3}", "{0} / {1} · {2} · Temps restant {3}"),
            ["SHA-256 · expected {0}… · got {1}…"] =
                UpdatePageText("SHA-256 · 预期 {0}… · 实际 {1}…", "SHA-256 · अपेक्षित {0}… · मिला {1}…", "SHA-256 · esperado {0}… · recibido {1}…", "SHA-256 · attendu {0}… · reçu {1}…"),
            ["GitHub raw"] =
                UpdatePageText("GitHub 原始文件", "GitHub की मूल फ़ाइल", "Archivo de GitHub", "Fichier brut de GitHub"),
            ["npm registry"] =
                UpdatePageText("npm 官方源", "npm रजिस्ट्री", "Registro de npm", "Registre npm"),
            ["Local test feed"] =
                UpdatePageText("本地测试源", "स्थानीय परीक्षण स्रोत", "Origen de pruebas local", "Source de test locale"),
            ["This update needs version {0} or newer. Install the full package manually instead of updating in place."] =
                UpdatePageText("此更新需要 {0} 或更高版本。请手动安装完整安装包。", "इस अपडेट के लिए {0} या नया संस्करण चाहिए। पूरा पैकेज मैन्युअल रूप से इंस्टॉल करें।", "Esta actualización requiere la versión {0} o posterior. Instala el paquete completo manualmente.", "Cette mise à jour nécessite la version {0} ou une version ultérieure. Installez le paquet complet manuellement."),
            ["The update feed has no release yet. Click Retry to check again, or open the logs folder to see each attempt."] =
                UpdatePageText("可稍后点击“重试”，或打开日志文件夹查看检查记录。", "बाद में “फिर कोशिश करें” चुनें या जाँच का इतिहास देखने के लिए लॉग फ़ोल्डर खोलें।", "Selecciona «Reintentar» más tarde o abre la carpeta de registros para ver los intentos.", "Réessayez plus tard ou ouvrez le dossier des journaux pour consulter les tentatives."),
            ["The update check failed. Click Retry to check again."] =
                UpdatePageText("无法检查更新，请点击“重试”。", "अपडेट की जाँच विफल हुई। “फिर कोशिश करें” चुनें।", "No se pudo buscar actualizaciones. Selecciona «Reintentar».", "Échec de la recherche. Sélectionnez « Réessayer »."),
            ["The download failed. Click Switch source and retry to use another address, or open the logs folder for details."] =
                UpdatePageText("下载失败，请点击“换源重试”或打开日志文件夹查看详情。", "डाउनलोड विफल हुआ। “स्रोत बदलकर फिर कोशिश करें” चुनें या लॉग फ़ोल्डर खोलें।", "Error de descarga. Selecciona «Cambiar de origen y reintentar» o abre los registros.", "Échec du téléchargement. Sélectionnez « Changer de source et réessayer » ou ouvrez les journaux."),
            ["The update could not be installed. Click Retry, or open the logs folder for details."] =
                UpdatePageText("安装失败，请点击“重试”或打开日志文件夹查看详情。", "अपडेट इंस्टॉल नहीं हो सका। “फिर कोशिश करें” चुनें या लॉग फ़ोल्डर खोलें।", "No se pudo instalar la actualización. Selecciona «Reintentar» o abre los registros.", "Échec de l’installation. Sélectionnez « Réessayer » ou ouvrez les journaux."),
            ["The update failed. Click Retry to try again."] =
                UpdatePageText("请点击“重试”再次尝试。", "“फिर कोशिश करें” चुनें।", "Selecciona «Reintentar» para volver a intentarlo.", "Sélectionnez « Réessayer » pour réessayer."),
            ["The package SHA-256 does not match the manifest, so the file was deleted. Click Switch source and retry to download it again."] =
                UpdatePageText("更新包的 SHA-256 校验值不符，文件已删除。请点击“换源重试”重新下载。", "SHA-256 मेल नहीं खाया, इसलिए फ़ाइल हटा दी गई। “स्रोत बदलकर फिर कोशिश करें” चुनें।", "El SHA-256 no coincide. Se eliminó el archivo. Selecciona «Cambiar de origen y reintentar».", "Le SHA-256 diffère de la valeur attendue. Fichier supprimé. Sélectionnez « Changer de source et réessayer »."),
            ["The package size does not match the manifest, so the file was deleted. Click Switch source and retry to download it again."] =
                UpdatePageText("更新包大小与清单不符，文件已删除。请点击“换源重试”重新下载。", "पैकेज का आकार मेल नहीं खाया, इसलिए फ़ाइल हटा दी गई। “स्रोत बदलकर फिर कोशिश करें” चुनें।", "El tamaño del paquete no coincide. Se eliminó el archivo. Selecciona «Cambiar de origen y reintentar».", "La taille du paquet est incorrecte. Fichier supprimé. Sélectionnez « Changer de source et réessayer »."),
            ["The package could not be read, so verification did not finish. Click Switch source and retry to download it again."] =
                UpdatePageText("无法读取更新包，校验未完成。请点击“换源重试”重新下载。", "पैकेज पढ़ा नहीं जा सका। जाँच अधूरी है। “स्रोत बदलकर फिर कोशिश करें” चुनें।", "No se pudo leer ni verificar el paquete. Selecciona «Cambiar de origen y reintentar».", "Impossible de lire et de vérifier le paquet. Sélectionnez « Changer de source et réessayer »."),
            ["The downloaded package is gone. Click Switch source and retry to download it again."] =
                UpdatePageText("找不到已下载的更新包，请点击“换源重试”重新下载。", "डाउनलोड किया गया पैकेज नहीं मिला। “स्रोत बदलकर फिर कोशिश करें” चुनें।", "No se encuentra el paquete descargado. Selecciona «Cambiar de origen y reintentar».", "Paquet téléchargé introuvable. Sélectionnez « Changer de source et réessayer »."),
            ["Verification was cancelled. Click Retry to download the package again."] =
                UpdatePageText("校验已取消，请点击“重试”重新下载。", "जाँच रद्द हुई। दोबारा डाउनलोड करने के लिए “फिर कोशिश करें” चुनें।", "Verificación cancelada. Selecciona «Reintentar» para descargar de nuevo.", "Vérification annulée. Sélectionnez « Réessayer » pour relancer le téléchargement."),
            ["The package could not be verified. Click Switch source and retry to download it again."] =
                UpdatePageText("无法校验更新包，请点击“换源重试”重新下载。", "पैकेज की जाँच नहीं हो सकी। “स्रोत बदलकर फिर कोशिश करें” चुनें।", "No se pudo verificar el paquete. Selecciona «Cambiar de origen y reintentar».", "Impossible de vérifier le paquet. Sélectionnez « Changer de source et réessayer »."),
        };

    private static Dictionary<string, string> UpdatePageText(string zh, string hi, string es, string fr) =>
        new(StringComparer.Ordinal)
        {
            ["zh-CN"] = zh, ["hi-IN"] = hi, ["es-ES"] = es, ["fr-FR"] = fr
        };
}
