using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;

namespace Fylr;

// Task Manager interface languages. English text is the key; a language supplies translations for the strings it
// covers and anything missing stays English. "System" follows the Windows display language when it is supported.
// Arabic also turns the page right-to-left. Add a language by adding a table here.
internal static class TaskManagerLanguage
{
    internal static readonly (string Id, string Name)[] Available =
    [
        ("System", "Windows display language"), ("en", "English"), ("ar", "العربية"),
        .. Array.ConvertAll(TaskManagerTranslations.Languages, language => (language.Id, language.Name + " · machine translation"))
    ];

    static string current = "en";
    internal static string Current => current;
    internal static bool RightToLeft => current == "ar";
    internal static FlowDirection Direction => RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    internal static void Apply(string? choice)
    {
        var culture = CultureInfo.CurrentUICulture;
        var id = choice is null or "" or "System"
            ? culture.TwoLetterISOLanguageName == "zh"
                ? culture.Name is "zh-TW" or "zh-HK" or "zh-MO" || culture.Name.Contains("Hant", StringComparison.Ordinal) ? "zh-Hant" : "zh-Hans"
                : culture.TwoLetterISOLanguageName
            : choice;
        current = tables.ContainsKey(id) ? id : "en";
    }

    internal static bool HasArabic(string text)
    {
        foreach (var character in text) if (character is >= '\u0600' and <= '\u06FF') return true;
        return false;
    }

    internal static string L(string english)
    {
        if (current == "en" || string.IsNullOrEmpty(english)) return english;
        return tables.TryGetValue(current, out var table) && table.TryGetValue(english, out var text) ? text : english;
    }

    // Built on first use, after every table below is initialised.
    static Dictionary<string, Dictionary<string, string>>? builtTables;
    static Dictionary<string, Dictionary<string, string>> tables => builtTables ??= BuildTables();

    static Dictionary<string, Dictionary<string, string>> BuildTables()
    {
        var all = new Dictionary<string, Dictionary<string, string>>(arabic, StringComparer.Ordinal);
        foreach (var (id, _, text) in TaskManagerTranslations.Languages) all[id] = TaskManagerTranslations.Table(text);
        return all;
    }

    static readonly Dictionary<string, Dictionary<string, string>> arabic = new(StringComparer.Ordinal)
    {
        ["ar"] = new(StringComparer.Ordinal)
        {
            // Pages
            ["Processes"] = "العمليات", ["Performance"] = "الأداء", ["Resources"] = "الموارد", ["Resource history"] = "سجل الموارد",
            ["History"] = "السجل", ["App history"] = "سجل التطبيقات", ["Startup"] = "بدء التشغيل", ["Startup apps"] = "تطبيقات بدء التشغيل",
            ["Users"] = "المستخدمون", ["Details"] = "التفاصيل", ["Services"] = "الخدمات", ["Connections"] = "الاتصالات",
            ["File locks"] = "أقفال الملفات", ["Limits"] = "الحدود", ["App limits"] = "حدود التطبيقات", ["Settings"] = "الإعدادات",
            // Header actions
            ["End task"] = "إنهاء المهمة", ["Efficiency mode"] = "وضع الكفاءة", ["Run new task"] = "تشغيل مهمة جديدة",
            ["Pause updates"] = "إيقاف التحديث مؤقتًا", ["Resume updates"] = "استئناف التحديث", ["Mini monitor"] = "المراقب المصغر",
            ["Enable or disable"] = "تمكين أو تعطيل", ["Start"] = "بدء", ["Stop"] = "إيقاف", ["Restart"] = "إعادة التشغيل",
            ["Delete usage history"] = "حذف سجل الاستخدام", ["Enable network rates"] = "تمكين معدلات الشبكة",
            ["Apps"] = "التطبيقات", ["Process tree"] = "شجرة العمليات", ["List"] = "قائمة", ["Find window"] = "البحث عن نافذة",
            ["Hide Windows processes"] = "إخفاء عمليات Windows", ["Show"] = "عرض", ["Protocol"] = "البروتوكول", ["State"] = "الحالة", ["System"] = "النظام",
            ["All"] = "الكل", ["Running"] = "قيد التشغيل", ["Stopped"] = "متوقفة", ["Enabled"] = "ممكّن", ["Disabled"] = "معطّل",
            ["Registry"] = "السجل", ["Startup folder"] = "مجلد بدء التشغيل", ["Scheduled tasks"] = "المهام المجدولة",
            ["Shown"] = "ظاهرة", ["Hidden"] = "مخفية", ["Established"] = "متصل", ["Listening"] = "استماع",
            // Groups and statuses
            ["Background processes"] = "عمليات الخلفية", ["Windows processes"] = "عمليات Windows", ["Not responding"] = "لا يستجيب",
            ["Suspended"] = "معلّقة", ["Possible handle leak"] = "تسرب محتمل في المؤشرات", ["Child processes piling up"] = "تراكم العمليات الفرعية",
            ["Leftover process"] = "عملية متبقية", ["This PC"] = "هذا الكمبيوتر", ["Open performance"] = "فتح الأداء",
            // Columns
            ["Process"] = "العملية", ["Name"] = "الاسم", ["PID"] = "المعرف", ["Status"] = "الحالة", ["User name"] = "اسم المستخدم", ["CPU"] = "المعالج",
            ["Memory"] = "الذاكرة", ["I/O"] = "الإدخال/الإخراج", ["I/O read"] = "قراءة", ["I/O write"] = "كتابة", ["GPU"] = "وحدة الرسومات",
            ["TCP"] = "TCP", ["Download"] = "تنزيل", ["Upload"] = "رفع", ["Priority"] = "الأولوية", ["Threads"] = "مؤشرات الترابط",
            ["Handles"] = "المؤشرات", ["Started"] = "وقت البدء", ["Description"] = "الوصف", ["Path"] = "المسار",
            ["Memory priority"] = "أولوية الذاكرة", ["Power usage"] = "استهلاك الطاقة", ["I/O priority"] = "أولوية الإدخال/الإخراج",
            ["Parent PID"] = "معرف الأصل", ["Session"] = "الجلسة", ["Architecture"] = "البنية", ["Command line"] = "سطر الأوامر",
            ["Elevated"] = "مرفوعة", ["Working set"] = "مجموعة العمل", ["Peak working set"] = "ذروة مجموعة العمل", ["Commit size"] = "حجم الالتزام",
            ["Peak commit"] = "ذروة الالتزام", ["Virtual size"] = "الحجم الظاهري", ["Page faults"] = "أخطاء الصفحات", ["CPU time"] = "وقت المعالج",
            ["Kernel time"] = "وقت النواة", ["Context switches"] = "تبديلات السياق", ["Total read"] = "إجمالي القراءة", ["Total written"] = "إجمالي الكتابة",
            ["Startup type"] = "نوع بدء التشغيل", ["Publisher"] = "الناشر", ["Local endpoint"] = "الطرف المحلي", ["Remote endpoint"] = "الطرف البعيد",
            // Menus
            ["Switch to"] = "التبديل إلى", ["Window"] = "النافذة", ["Restore"] = "استعادة", ["Minimize"] = "تصغير", ["Maximize"] = "تكبير", ["Close"] = "إغلاق",
            ["End process tree"] = "إنهاء شجرة العمليات", ["Turn off efficiency mode"] = "إيقاف وضع الكفاءة", ["Search online"] = "البحث عبر الإنترنت",
            ["Go to service(s)"] = "الانتقال إلى الخدمات", ["Go to details"] = "الانتقال إلى التفاصيل", ["Open file location"] = "فتح موقع الملف",
            ["Properties"] = "الخصائص", ["Set affinity…"] = "تعيين التقارب…", ["Enable efficiency mode on future launches"] = "تمكين وضع الكفاءة عند التشغيل لاحقًا",
            ["Resume"] = "استئناف", ["Suspend"] = "تعليق", ["Create memory dump file…"] = "إنشاء ملف تفريغ الذاكرة…", ["Debug"] = "تصحيح الأخطاء",
            ["Watch this program"] = "مراقبة هذا البرنامج", ["Show network connections…"] = "عرض اتصالات الشبكة…", ["Show loaded modules…"] = "عرض الوحدات المحمّلة…",
            ["End all with this name"] = "إنهاء كل ما يحمل هذا الاسم", ["Copy"] = "نسخ", ["Copy row"] = "نسخ الصف", ["Copy selected rows"] = "نسخ الصفوف المحددة",
            ["Copy name"] = "نسخ الاسم", ["Copy PID"] = "نسخ المعرف", ["Copy path"] = "نسخ المسار", ["Copy command line"] = "نسخ سطر الأوامر",
            ["Restart Windows Explorer"] = "إعادة تشغيل مستكشف Windows", ["Expand"] = "توسيع", ["Collapse"] = "طي",
            ["Realtime"] = "في الوقت الحقيقي", ["High"] = "عالية", ["Above normal"] = "أعلى من العادية", ["Normal"] = "عادية",
            ["Below normal"] = "أقل من العادية", ["Low"] = "منخفضة", ["Very low"] = "منخفضة جدًا",
            ["Columns"] = "الأعمدة", ["Reset columns"] = "إعادة تعيين الأعمدة", ["Copy local address"] = "نسخ العنوان المحلي",
            ["Copy remote address"] = "نسخ العنوان البعيد", ["Open Services console"] = "فتح وحدة تحكم الخدمات", ["Delete service…"] = "حذف الخدمة…",
            ["Copy command"] = "نسخ الأمر", ["Automatic"] = "تلقائي", ["Automatic (delayed)"] = "تلقائي (مؤجل)", ["Manual"] = "يدوي",
            // Settings
            ["Language"] = "اللغة", ["Windows display language"] = "لغة عرض Windows",
            ["Search settings"] = "البحث في الإعدادات", ["Appearance"] = "المظهر", ["Interface scale"] = "حجم الواجهة", ["Font"] = "الخط",
            ["Animations"] = "الحركات", ["Off"] = "إيقاف", ["Subtle"] = "خفيفة", ["Smooth"] = "سلسة", ["Lists"] = "القوائم", ["Edit"] = "تحرير",
            ["(none)"] = "(لا شيء)", ["Save"] = "حفظ", ["About"] = "حول", ["Fylr default"] = "خط Fylr الافتراضي",
            ["Background service (no UAC prompts)"] = "خدمة الخلفية (بدون مطالبات التحكم بحساب المستخدم)", ["Show the tips again"] = "إظهار التلميحات مرة أخرى",
            ["Next"] = "التالي", ["Skip"] = "تخطي", ["Done"] = "تم", ["Fylr Task Manager"] = "مدير مهام Fylr",
            ["Always show (even when Windows processes are hidden)"] = "إظهار دائمًا (حتى عند إخفاء عمليات Windows)",
            ["Also hide (programs to keep out of the Processes list)"] = "إخفاء أيضًا (برامج لا تظهر في قائمة العمليات)",
            ["Ignore leak warnings for"] = "تجاهل تحذيرات التسرب لـ", ["Hide this program"] = "إخفاء هذا البرنامج", ["Always show this program"] = "إظهار هذا البرنامج دائمًا",
            ["Ignore leak warnings for this program"] = "تجاهل تحذيرات التسرب لهذا البرنامج", ["Drag a header to move its column"] = "اسحب رأس العمود لنقله",
            ["Welcome to Fylr Task Manager"] = "مرحبًا بك في مدير مهام Fylr", ["Right-click anything"] = "انقر بزر الماوس الأيمن على أي شيء",
            ["Choose your columns"] = "اختر أعمدتك", ["Hold Ctrl to freeze"] = "اضغط مع الاستمرار على Ctrl للتجميد", ["No more prompts"] = "لا مزيد من المطالبات",
            // Disk health and sensors
            ["Health"] = "الحالة الصحية", ["Temperature"] = "درجة الحرارة", ["Life used"] = "العمر المستهلك", ["Power-on hours"] = "ساعات التشغيل",
            ["Data written"] = "البيانات المكتوبة", ["Data read"] = "البيانات المقروءة", ["Media errors"] = "أخطاء الوسائط", ["Health source"] = "مصدر الحالة",
            ["Good"] = "جيدة", ["Warning"] = "تحذير", ["Bad"] = "سيئة", ["Unknown"] = "غير معروفة", ["Thermal zone"] = "منطقة حرارية", ["fan"] = "المروحة",
            ["Battery health"] = "صحة البطارية", ["cycles"] = "دورات", ["charging"] = "شحن", ["discharging"] = "تفريغ", ["Battery"] = "البطارية",
            ["Turn on the background service to read SMART from this drive"] = "شغّل خدمة الخلفية لقراءة SMART من هذا القرص",
            // Side panel, tiles and notifications
            ["Installed memory"] = "الذاكرة المثبتة", ["Disk"] = "القرص", ["Network"] = "الشبكة", ["Uptime"] = "مدة التشغيل", ["User"] = "المستخدم",
            ["TCP connections"] = "اتصالات TCP", ["Commit"] = "الالتزام", ["Select a process first."] = "حدد عملية أولاً.", ["Path copied."] = "تم نسخ المسار.",
            ["Restarted Windows Explorer."] = "تمت إعادة تشغيل مستكشف Windows.", ["Windows could not restart Explorer."] = "تعذر على Windows إعادة تشغيل المستكشف.",
            ["Windows could not change the selected processes."] = "تعذر على Windows تغيير العمليات المحددة.", ["Connection closed."] = "تم إغلاق الاتصال.",
            ["Debugger started."] = "بدأ مصحح الأخطاء.", ["End task"] = "إنهاء المهمة", ["Set priority"] = "تعيين الأولوية", ["Run new task"] = "تشغيل مهمة جديدة",
            ["Run with administrator rights?"] = "هل تريد التشغيل بصلاحيات المسؤول؟", ["Run elevated"] = "تشغيل بصلاحيات مرتفعة",
            ["Windows Explorer"] = "مستكشف Windows", ["Search"] = "بحث", ["Restart Windows Explorer?"] = "هل تريد إعادة تشغيل مستكشف Windows؟",
        }
    };
}

sealed partial class FylrWindow
{
    sealed partial class TaskManagerPage
    {
        static string L(string english) => TaskManagerLanguage.L(english);

        // Notifications and confirmations shown by the Task Manager, translated where the text is known.
        void Say(string text) => w.Notify(L(text));

        bool Confirm(string title, string subject, string detail, string action, string glyph, bool destructive = false) =>
            w.ConfirmAction(L(title), L(subject), L(detail), L(action), glyph, destructive);

        bool ConfirmChange(string artwork, string title, string subject, string explanation, string action, bool requiresElevation = true) =>
            w.ConfirmWindowsChange(artwork, L(title), subject, L(explanation), L(action), requiresElevation);

        // A capsule built with its English label (which picks its icon colour) shows the translated caption.
        static T Localized<T>(T button) where T : System.Windows.Controls.ContentControl
        {
            if (button.Content is System.Windows.Controls.StackPanel { Children.Count: 2 } panel && panel.Children[1] is System.Windows.Controls.TextBlock text)
                text.Text = L(text.Text);
            if (button.ToolTip is string tip) button.ToolTip = L(tip);
            return button;
        }

        // Menu entries keep the icon and colour chosen from the English label and show the translation.
        static new System.Windows.Controls.MenuItem MenuAction(string text, Action click, string? key = null, string? glyph = null)
        {
            var item = FylrWindow.MenuAction(text, click, key, glyph);
            item.Header = L(text);
            return item;
        }

        static new System.Windows.Controls.MenuItem MenuEntry(string text, string? glyph = null, string? color = null)
        {
            var item = FylrWindow.MenuEntry(text, glyph, color);
            item.Header = L(text);
            return item;
        }

        static new System.Windows.Controls.MenuItem CheckedMenu(string label, bool on, Action action)
        {
            var item = FylrWindow.CheckedMenu(label, on, action);
            item.Header = L(label);
            return item;
        }
    }
}
