using System;
using System.Collections.Generic;

namespace PreySense.Frontend.Services;

public static partial class LocalizationService
{
    internal static readonly Dictionary<string, Dictionary<string, string>> DeviceServicesStrings =
        new(StringComparer.Ordinal)
        {
            ["{0} services"] =
                ServiceText("{0} 服务", "{0} सेवाएँ", "Servicios de {0}", "Services {0}"),
            ["Vendor services"] =
                ServiceText("厂商服务", "निर्माता की सेवाएँ", "Servicios del fabricante", "Services du fabricant"),
            ["Vendor features"] =
                ServiceText("原厂功能", "निर्माता की सुविधाएँ", "Funciones del fabricante", "Fonctions du fabricant"),
            ["Use original service settings"] =
                ServiceText("使用原有服务设置", "सेवाओं की मूल सेटिंग इस्तेमाल करें", "Usar la configuración original de los servicios", "Utiliser les réglages d’origine des services"),
            ["Turning this off pauses managed services. PredatorSense, hotkeys and some fan controls may stop working."] =
                ServiceText("关闭后会暂停可管理的服务，可能影响 PredatorSense、热键和部分风扇控制。", "इसे बंद करने पर प्रबंधित सेवाएँ रुक जाएँगी। PredatorSense, हॉटकी और पंखे के कुछ नियंत्रण काम करना बंद कर सकते हैं।", "Al desactivar esta opción se pausan los servicios administrados. Puede afectar a PredatorSense, las teclas de acceso rápido y algunos controles del ventilador.", "La désactivation suspend les services gérés. PredatorSense, les raccourcis et certaines commandes de ventilation peuvent cesser de fonctionner."),
            ["Turn this on to restore saved startup settings and restart previously running services."] =
                ServiceText("打开后将恢复保存的启动方式，并重新启动原先正在运行的服务。", "इसे चालू करने पर सेवाओं की सहेजी गई स्टार्टअप सेटिंग बहाल होंगी और पहले से चल रही सेवाएँ फिर शुरू होंगी।", "Activa esta opción para restaurar los ajustes de inicio y volver a iniciar los servicios que estaban en ejecución.", "Activez cette option pour rétablir les réglages de démarrage et relancer les services qui étaient en cours d’exécution."),
            ["Fan speed and mode switching"] =
                ServiceText("风扇转速与模式切换", "पंखे की गति और मोड बदलना", "Velocidad del ventilador y cambio de modo", "Vitesse du ventilateur et changement de mode"),
            ["Performix leaves the protected PSSvc service unchanged."] =
                ServiceText("所需的 PSSvc 服务受保护，Performix 不会更改它。", "इनके लिए ज़रूरी PSSvc सेवा सुरक्षित है। Performix इसे नहीं बदलता।", "Performix no modifica el servicio protegido PSSvc.", "Performix ne modifie pas le service protégé PSSvc."),
            ["Preview mode can only read the service status on this computer."] =
                ServiceText("预览模式下只能查看本机服务状态。", "पूर्वावलोकन में इस कंप्यूटर की सेवाओं की स्थिति केवल देखी जा सकती है।", "La vista previa solo permite consultar el estado de los servicios de este equipo.", "En mode aperçu, vous pouvez seulement consulter l’état des services de cet ordinateur."),
            ["The computer manufacturer could not be identified. Service controls are unavailable."] =
                ServiceText("未能识别电脑厂商，无法管理原厂服务。", "कंप्यूटर के निर्माता की पहचान नहीं हुई। सेवाओं का प्रबंधन उपलब्ध नहीं है।", "No se pudo identificar al fabricante del equipo. No se pueden administrar sus servicios.", "Le fabricant de cet ordinateur est inconnu. La gestion des services est indisponible."),
            ["You can view {0} services here. Changes are unavailable."] =
                ServiceText("当前仅支持查看 {0} 服务。", "यहाँ आप केवल {0} सेवाएँ देख सकते हैं।", "Los servicios de {0} son de solo lectura.", "Les services {0} sont en lecture seule."),
            ["No original settings were saved by the earlier version. Those changes cannot be restored automatically."] =
                ServiceText("旧版本没有保存原始设置，无法自动恢复此前的更改。", "पुराने संस्करण ने मूल सेटिंग नहीं सहेजी थीं। पुराने बदलाव अपने आप वापस नहीं लिए जा सकते।", "La versión anterior no guardó los ajustes originales. No se pueden restaurar automáticamente.", "La version précédente n’a pas enregistré les réglages d’origine. Leur restauration automatique est impossible."),
            ["Checking services…"] =
                ServiceText("正在读取服务…", "सेवाओं की जाँच हो रही है…", "Comprobando servicios…", "Vérification des services…"),
            ["Some services could not be checked. Refresh to try again."] =
                ServiceText("部分服务无法读取，请刷新重试。", "कुछ सेवाओं की जाँच नहीं हो सकी। रीफ़्रेश करके फिर कोशिश करें।", "No se pudieron comprobar algunos servicios. Actualiza la lista para reintentarlo.", "La vérification de certains services a échoué. Actualisez la liste pour réessayer."),
            ["No services are available to pause."] =
                ServiceText("当前没有可暂停的服务。", "अभी कोई सेवा रोकी नहीं जा सकती।", "No hay servicios que se puedan pausar.", "Aucun service ne peut être suspendu."),
            ["Some service settings could not be applied."] =
                ServiceText("部分服务设置未能应用。", "कुछ सेवा सेटिंग लागू नहीं हो सकीं।", "No se pudieron aplicar algunos ajustes de los servicios.", "Certains réglages des services n’ont pas pu être appliqués."),
            ["Service status"] =
                ServiceText("服务状态", "सेवाओं की स्थिति", "Estado de los servicios", "État des services"),
            ["Refresh service status"] =
                ServiceText("刷新服务状态", "सेवाओं की स्थिति रीफ़्रेश करें", "Actualizar el estado de los servicios", "Actualiser l’état des services"),
            ["Incomplete list"] =
                ServiceText("列表不完整", "सूची अधूरी है", "Lista incompleta", "Liste incomplète"),
            ["{0} verified · {1} unknown"] =
                ServiceText("已确认 {0} 项 · 未知 {1} 项", "{0} की पुष्टि हुई · {1} अज्ञात", "{0} verificados · {1} sin confirmar", "{0} vérifiés · {1} inconnus"),
            ["{0} installed · {1} running"] =
                ServiceText("已安装 {0} 项 · 运行中 {1} 项", "{0} इंस्टॉल · {1} चालू", "{0} instalados · {1} en ejecución", "{0} installés · {1} en cours"),
            ["No installed services were found in this list."] =
                ServiceText("列表中的服务均未安装。", "इस सूची की कोई सेवा इंस्टॉल नहीं है।", "Ningún servicio de esta lista está instalado.", "Aucun service de cette liste n’est installé."),
            ["Not installed ({0})"] =
                ServiceText("未安装的服务（{0}）", "इंस्टॉल नहीं हैं ({0})", "Sin instalar ({0})", "Non installés ({0})"),
            ["{0} · Read-only"] =
                ServiceText("{0} · 只读", "{0} · केवल पढ़ने के लिए", "{0} · Solo lectura", "{0} · Lecture seule"),
            ["Disabled"] =
                ServiceText("已禁用", "अक्षम", "Deshabilitado", "Désactivé"),
            ["Not running"] =
                ServiceText("未运行", "बंद है", "Inactivo", "À l’arrêt"),
            ["Status unknown"] =
                ServiceText("状态未知", "स्थिति अज्ञात", "Sin confirmar", "État inconnu"),
            ["Unknown purpose"] =
                ServiceText("用途未知", "उद्देश्य अज्ञात", "Función desconocida", "Rôle inconnu"),
            ["Performix will save the current settings, then stop and disable only the services listed below."] =
                ServiceText("Performix 会先保存当前设置，再停止并禁用下列服务。", "Performix मौजूदा सेटिंग सहेजकर केवल नीचे दी गई सेवाओं को रोकेगा और अक्षम करेगा।", "Performix guardará la configuración actual y luego detendrá y deshabilitará solo los servicios indicados a continuación.", "Performix enregistrera les réglages actuels avant d’arrêter et de désactiver uniquement les services suivants."),
            ["Pause Acer services?"] =
                ServiceText("暂停 Acer 服务？", "Acer सेवाएँ रोकें?", "¿Pausar servicios de Acer?", "Suspendre les services Acer ?"),
            ["Stop and disable"] =
                ServiceText("停止并禁用", "रोकें और अक्षम करें", "Detener y deshabilitar", "Arrêter et désactiver"),
            ["Lighting control (keyboard and light bars)"] =
                ServiceText("键盘与灯条灯效", "कीबोर्ड और लाइट बार की रोशनी", "Iluminación del teclado y las barras de luz", "Éclairage du clavier et des barres lumineuses"),
            ["Macro and hotkey support"] =
                ServiceText("宏与热键", "मैक्रो और हॉटकी", "Macros y teclas de acceso rápido", "Macros et touches de raccourci"),
            ["Hotkeys and system monitoring"] =
                ServiceText("热键与系统监控", "हॉटकी और सिस्टम की निगरानी", "Teclas rápidas y supervisión del sistema", "Raccourcis et surveillance du système"),
            ["Quick Access shortcuts"] =
                ServiceText("Quick Access 快捷操作", "Quick Access शॉर्टकट", "Atajos de Quick Access", "Raccourcis Quick Access"),
            ["Care Center background agent"] =
                ServiceText("Care Center 后台服务", "Care Center की पृष्ठभूमि सेवा", "Servicio en segundo plano de Care Center", "Service en arrière-plan de Care Center"),
            ["Device information agent"] =
                ServiceText("设备信息读取", "डिवाइस की जानकारी", "Información del dispositivo", "Informations sur l’appareil"),
            ["Enables Acer peripherals and sensors"] =
                ServiceText("Acer 外设与传感器", "Acer बाहरी डिवाइस और सेंसर", "Periféricos y sensores de Acer", "Périphériques et capteurs Acer"),
            ["General Acer background service"] =
                ServiceText("Acer 通用后台服务", "Acer की सामान्य पृष्ठभूमि सेवा", "Servicio general de Acer", "Service général en arrière-plan d’Acer"),
            ["Acer central service"] =
                ServiceText("Acer 中央服务", "Acer की केंद्रीय सेवा", "Servicio central de Acer", "Service central Acer"),
            ["Hardware control (fan and performance)"] =
                ServiceText("风扇与性能控制", "पंखे और प्रदर्शन का नियंत्रण", "Control de ventilación y rendimiento", "Commande du ventilateur et des performances"),
            ["Predator Sense main service"] =
                ServiceText("PredatorSense 主服务", "PredatorSense की मुख्य सेवा", "Servicio principal de PredatorSense", "Service principal de PredatorSense"),
            ["Acer smart assistant"] =
                ServiceText("Acer 智能助手", "Acer का स्मार्ट असिस्टेंट", "Asistente inteligente de Acer", "Assistant intelligent Acer"),
        };

    private static Dictionary<string, string> ServiceText(string zh, string hi, string es, string fr)
        => new(StringComparer.Ordinal)
        {
            ["zh-CN"] = zh,
            ["hi-IN"] = hi,
            ["es-ES"] = es,
            ["fr-FR"] = fr,
        };
}
