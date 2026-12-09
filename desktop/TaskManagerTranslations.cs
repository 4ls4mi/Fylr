using System;
using System.Collections.Generic;

namespace Fylr;

// Machine-translated Task Manager strings for the languages Argus offers (German, Spanish, French, Japanese, Korean,
// Brazilian Portuguese, Russian, Turkish, Simplified and Traditional Chinese). They cover the most visible text
// (pages, actions, columns, groups, the main menu entries); anything else stays English. A native speaker review is
// welcome: each row lines up with Keys below.
internal static partial class TaskManagerTranslations
{
    internal static readonly string[] Keys =
    [
        "Processes", "Performance", "Resources", "History", "Startup", "Users", "Details", "Services", "Connections", "File locks", "Limits", "Settings",
        "End task", "Efficiency mode", "Run new task", "Pause updates", "Resume updates", "Start", "Stop", "Restart",
        "Apps", "Process tree", "List", "Find window", "Hide Windows processes", "Background processes", "Windows processes", "Not responding", "Suspended", "This PC",
        "Process", "Name", "Status", "User name", "CPU", "Memory", "Disk", "Network", "Download", "Upload", "Priority", "Threads", "Handles", "Description", "Path",
        "End process tree", "Open file location", "Properties", "Search online", "Go to details", "Copy", "Columns", "Reset columns", "Language", "Switch to", "Suspend", "Resume",
        "Health", "Temperature", "Background service (no UAC prompts)", "Search settings", "About",
    ];

    internal static readonly (string Id, string Name, string[] Text)[] Languages =
    [
        ("de", "Deutsch", [
            "Prozesse", "Leistung", "Ressourcen", "Verlauf", "Autostart", "Benutzer", "Details", "Dienste", "Verbindungen", "Dateisperren", "Grenzen", "Einstellungen",
            "Task beenden", "Effizienzmodus", "Neuen Task ausführen", "Aktualisierung anhalten", "Aktualisierung fortsetzen", "Starten", "Beenden", "Neu starten",
            "Apps", "Prozessbaum", "Liste", "Fenster suchen", "Windows-Prozesse ausblenden", "Hintergrundprozesse", "Windows-Prozesse", "Reagiert nicht", "Angehalten", "Dieser PC",
            "Prozess", "Name", "Status", "Benutzername", "CPU", "Arbeitsspeicher", "Datenträger", "Netzwerk", "Download", "Upload", "Priorität", "Threads", "Handles", "Beschreibung", "Pfad",
            "Prozessstruktur beenden", "Dateispeicherort öffnen", "Eigenschaften", "Online suchen", "Zu Details wechseln", "Kopieren", "Spalten", "Spalten zurücksetzen", "Sprache", "Wechseln zu", "Anhalten", "Fortsetzen",
            "Zustand", "Temperatur", "Hintergrunddienst (keine UAC-Abfragen)", "Einstellungen durchsuchen", "Info"]),
        ("es", "Español", [
            "Procesos", "Rendimiento", "Recursos", "Historial", "Inicio", "Usuarios", "Detalles", "Servicios", "Conexiones", "Bloqueos de archivos", "Límites", "Configuración",
            "Finalizar tarea", "Modo de eficiencia", "Ejecutar nueva tarea", "Pausar actualizaciones", "Reanudar actualizaciones", "Iniciar", "Detener", "Reiniciar",
            "Aplicaciones", "Árbol de procesos", "Lista", "Buscar ventana", "Ocultar procesos de Windows", "Procesos en segundo plano", "Procesos de Windows", "No responde", "Suspendido", "Este equipo",
            "Proceso", "Nombre", "Estado", "Nombre de usuario", "CPU", "Memoria", "Disco", "Red", "Descarga", "Subida", "Prioridad", "Subprocesos", "Identificadores", "Descripción", "Ruta",
            "Finalizar árbol de procesos", "Abrir ubicación del archivo", "Propiedades", "Buscar en línea", "Ir a detalles", "Copiar", "Columnas", "Restablecer columnas", "Idioma", "Cambiar a", "Suspender", "Reanudar",
            "Estado de salud", "Temperatura", "Servicio en segundo plano (sin avisos de UAC)", "Buscar en la configuración", "Acerca de"]),
        ("fr", "Français", [
            "Processus", "Performances", "Ressources", "Historique", "Démarrage", "Utilisateurs", "Détails", "Services", "Connexions", "Verrous de fichiers", "Limites", "Paramètres",
            "Fin de tâche", "Mode efficacité", "Exécuter une nouvelle tâche", "Suspendre les mises à jour", "Reprendre les mises à jour", "Démarrer", "Arrêter", "Redémarrer",
            "Applications", "Arborescence des processus", "Liste", "Trouver une fenêtre", "Masquer les processus Windows", "Processus en arrière-plan", "Processus Windows", "Ne répond pas", "Suspendu", "Ce PC",
            "Processus", "Nom", "Statut", "Nom d’utilisateur", "Processeur", "Mémoire", "Disque", "Réseau", "Téléchargement", "Envoi", "Priorité", "Threads", "Handles", "Description", "Chemin",
            "Terminer l’arborescence", "Ouvrir l’emplacement du fichier", "Propriétés", "Rechercher en ligne", "Accéder aux détails", "Copier", "Colonnes", "Réinitialiser les colonnes", "Langue", "Basculer vers", "Suspendre", "Reprendre",
            "Santé", "Température", "Service d’arrière-plan (sans invite UAC)", "Rechercher dans les paramètres", "À propos"]),
        ("ja", "日本語", [
            "プロセス", "パフォーマンス", "リソース", "履歴", "スタートアップ", "ユーザー", "詳細", "サービス", "接続", "ファイルロック", "制限", "設定",
            "タスクの終了", "効率モード", "新しいタスクの実行", "更新の一時停止", "更新の再開", "開始", "停止", "再起動",
            "アプリ", "プロセスツリー", "一覧", "ウィンドウを探す", "Windows プロセスを隠す", "バックグラウンド プロセス", "Windows プロセス", "応答なし", "中断", "この PC",
            "プロセス", "名前", "状態", "ユーザー名", "CPU", "メモリ", "ディスク", "ネットワーク", "ダウンロード", "アップロード", "優先度", "スレッド", "ハンドル", "説明", "パス",
            "プロセスツリーの終了", "ファイルの場所を開く", "プロパティ", "オンライン検索", "詳細に移動", "コピー", "列", "列をリセット", "言語", "切り替え", "中断", "再開",
            "健康状態", "温度", "バックグラウンド サービス (UAC 確認なし)", "設定を検索", "バージョン情報"]),
        ("ko", "한국어", [
            "프로세스", "성능", "리소스", "기록", "시작 프로그램", "사용자", "세부 정보", "서비스", "연결", "파일 잠금", "제한", "설정",
            "작업 끝내기", "효율성 모드", "새 작업 실행", "업데이트 일시 중지", "업데이트 다시 시작", "시작", "중지", "다시 시작",
            "앱", "프로세스 트리", "목록", "창 찾기", "Windows 프로세스 숨기기", "백그라운드 프로세스", "Windows 프로세스", "응답 없음", "일시 중단됨", "내 PC",
            "프로세스", "이름", "상태", "사용자 이름", "CPU", "메모리", "디스크", "네트워크", "다운로드", "업로드", "우선 순위", "스레드", "핸들", "설명", "경로",
            "프로세스 트리 끝내기", "파일 위치 열기", "속성", "온라인 검색", "세부 정보로 이동", "복사", "열", "열 초기화", "언어", "전환", "일시 중단", "다시 시작",
            "상태", "온도", "백그라운드 서비스(UAC 확인 없음)", "설정 검색", "정보"]),
        ("pt", "Português (Brasil)", [
            "Processos", "Desempenho", "Recursos", "Histórico", "Inicialização", "Usuários", "Detalhes", "Serviços", "Conexões", "Bloqueios de arquivo", "Limites", "Configurações",
            "Finalizar tarefa", "Modo de eficiência", "Executar nova tarefa", "Pausar atualizações", "Retomar atualizações", "Iniciar", "Parar", "Reiniciar",
            "Aplicativos", "Árvore de processos", "Lista", "Localizar janela", "Ocultar processos do Windows", "Processos em segundo plano", "Processos do Windows", "Não respondendo", "Suspenso", "Este computador",
            "Processo", "Nome", "Status", "Nome de usuário", "CPU", "Memória", "Disco", "Rede", "Download", "Upload", "Prioridade", "Threads", "Identificadores", "Descrição", "Caminho",
            "Finalizar árvore de processos", "Abrir local do arquivo", "Propriedades", "Pesquisar online", "Ir para detalhes", "Copiar", "Colunas", "Redefinir colunas", "Idioma", "Alternar para", "Suspender", "Retomar",
            "Integridade", "Temperatura", "Serviço em segundo plano (sem avisos do UAC)", "Pesquisar configurações", "Sobre"]),
        ("ru", "Русский", [
            "Процессы", "Производительность", "Ресурсы", "Журнал", "Автозагрузка", "Пользователи", "Подробности", "Службы", "Подключения", "Блокировки файлов", "Ограничения", "Параметры",
            "Снять задачу", "Режим эффективности", "Запустить новую задачу", "Приостановить обновление", "Возобновить обновление", "Запустить", "Остановить", "Перезапустить",
            "Приложения", "Дерево процессов", "Список", "Найти окно", "Скрыть процессы Windows", "Фоновые процессы", "Процессы Windows", "Не отвечает", "Приостановлен", "Этот компьютер",
            "Процесс", "Имя", "Состояние", "Имя пользователя", "ЦП", "Память", "Диск", "Сеть", "Загрузка", "Отправка", "Приоритет", "Потоки", "Дескрипторы", "Описание", "Путь",
            "Завершить дерево процессов", "Открыть расположение файла", "Свойства", "Поиск в Интернете", "Перейти к подробностям", "Копировать", "Столбцы", "Сбросить столбцы", "Язык", "Переключиться", "Приостановить", "Возобновить",
            "Состояние диска", "Температура", "Фоновая служба (без запросов UAC)", "Поиск в параметрах", "О программе"]),
        ("tr", "Türkçe", [
            "İşlemler", "Performans", "Kaynaklar", "Geçmiş", "Başlangıç", "Kullanıcılar", "Ayrıntılar", "Hizmetler", "Bağlantılar", "Dosya kilitleri", "Sınırlar", "Ayarlar",
            "Görevi sonlandır", "Verimlilik modu", "Yeni görev çalıştır", "Güncellemeleri duraklat", "Güncellemeleri sürdür", "Başlat", "Durdur", "Yeniden başlat",
            "Uygulamalar", "İşlem ağacı", "Liste", "Pencereyi bul", "Windows işlemlerini gizle", "Arka plan işlemleri", "Windows işlemleri", "Yanıt vermiyor", "Askıya alındı", "Bu bilgisayar",
            "İşlem", "Ad", "Durum", "Kullanıcı adı", "CPU", "Bellek", "Disk", "Ağ", "İndirme", "Yükleme", "Öncelik", "İş parçacıkları", "Tanıtıcılar", "Açıklama", "Yol",
            "İşlem ağacını sonlandır", "Dosya konumunu aç", "Özellikler", "Çevrimiçi ara", "Ayrıntılara git", "Kopyala", "Sütunlar", "Sütunları sıfırla", "Dil", "Geçiş yap", "Askıya al", "Sürdür",
            "Sağlık", "Sıcaklık", "Arka plan hizmeti (UAC istemi yok)", "Ayarlarda ara", "Hakkında"]),
        ("zh-Hans", "简体中文", [
            "进程", "性能", "资源", "历史记录", "启动", "用户", "详细信息", "服务", "连接", "文件锁定", "限制", "设置",
            "结束任务", "效率模式", "运行新任务", "暂停更新", "恢复更新", "启动", "停止", "重新启动",
            "应用", "进程树", "列表", "查找窗口", "隐藏 Windows 进程", "后台进程", "Windows 进程", "未响应", "已挂起", "此电脑",
            "进程", "名称", "状态", "用户名", "CPU", "内存", "磁盘", "网络", "下载", "上传", "优先级", "线程", "句柄", "描述", "路径",
            "结束进程树", "打开文件所在的位置", "属性", "在线搜索", "转到详细信息", "复制", "列", "重置列", "语言", "切换到", "挂起", "恢复",
            "健康状况", "温度", "后台服务（无 UAC 提示）", "搜索设置", "关于"]),
        ("zh-Hant", "繁體中文", [
            "處理程序", "效能", "資源", "歷程記錄", "啟動", "使用者", "詳細資料", "服務", "連線", "檔案鎖定", "限制", "設定",
            "結束工作", "效率模式", "執行新工作", "暫停更新", "繼續更新", "啟動", "停止", "重新啟動",
            "應用程式", "處理程序樹狀結構", "清單", "尋找視窗", "隱藏 Windows 處理程序", "背景處理程序", "Windows 處理程序", "沒有回應", "已暫停", "本機",
            "處理程序", "名稱", "狀態", "使用者名稱", "CPU", "記憶體", "磁碟", "網路", "下載", "上傳", "優先順序", "執行緒", "控制代碼", "描述", "路徑",
            "結束處理程序樹狀結構", "開啟檔案位置", "內容", "線上搜尋", "移至詳細資料", "複製", "欄", "重設欄", "語言", "切換至", "暫停", "繼續",
            "健康情況", "溫度", "背景服務（不會顯示 UAC 提示）", "搜尋設定", "關於"]),
    ];

    internal static Dictionary<string, string> Table(string[] text)
    {
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < Keys.Length && index < text.Length; index++) table[Keys[index]] = text[index];
        // Short page captions share the long names' translations.
        if (table.TryGetValue("History", out var history)) table.TryAdd("App history", history);
        if (table.TryGetValue("Resources", out var resources)) table.TryAdd("Resource history", resources);
        if (table.TryGetValue("Startup", out var startup)) table.TryAdd("Startup apps", startup);
        if (table.TryGetValue("Limits", out var limits)) table.TryAdd("App limits", limits);
        return table;
    }
}
