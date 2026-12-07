using System.Globalization;
using System.IO;

namespace MiniOCR.App.Services;

public sealed record LanguageOption(string Code, string DisplayName);

/// <summary>
/// Provides UI localization for English (default), Slovak, Polish, German, Czech, and Russian.
/// </summary>
public sealed class LocalizationService
{
    public const string DefaultLanguageCode = "en";

    public static IReadOnlyList<LanguageOption> SupportedLanguages { get; } =
    [
        new("en", "English"),
        new("sk", "Slovenčina"),
        new("pl", "Polski"),
        new("de", "Deutsch"),
        new("cs", "Čeština"),
        new("ru", "Русский")
    ];

    private static readonly HashSet<string> SupportedLanguageCodes =
        SupportedLanguages.Select(l => l.Code).ToHashSet(StringComparer.Ordinal);

    private static readonly Dictionary<string, Dictionary<string, string>> Translations = new()
    {
        ["WindowTitle"] = new()
        {
            ["en"] = "MiniOCR — MiniCPM-OCR 1.0 (1.3B)",
            ["sk"] = "MiniOCR — MiniCPM-OCR 1.0 (1.3B)",
            ["pl"] = "MiniOCR — MiniCPM-OCR 1.0 (1.3B)",
            ["de"] = "MiniOCR — MiniCPM-OCR 1.0 (1.3B)",
            ["cs"] = "MiniOCR — MiniCPM-OCR 1.0 (1.3B)",
            ["ru"] = "MiniOCR — MiniCPM-OCR 1.0 (1.3B)"
        },
        ["OpenFile"] = new()
        {
            ["en"] = "Open JPG / PDF...",
            ["sk"] = "Otvoriť JPG / PDF...",
            ["pl"] = "Otwórz JPG / PDF...",
            ["de"] = "JPG / PDF öffnen...",
            ["cs"] = "Otevřít JPG / PDF...",
            ["ru"] = "Открыть JPG / PDF..."
        },
        ["RunOcr"] = new()
        {
            ["en"] = "Run OCR",
            ["sk"] = "Spustiť OCR",
            ["pl"] = "Uruchom OCR",
            ["de"] = "OCR starten",
            ["cs"] = "Spustit OCR",
            ["ru"] = "Запустить OCR"
        },
        ["Cancel"] = new()
        {
            ["en"] = "Cancel",
            ["sk"] = "Zrušiť",
            ["pl"] = "Anuluj",
            ["de"] = "Abbrechen",
            ["cs"] = "Zrušit",
            ["ru"] = "Отмена"
        },
        ["PagesLabel"] = new()
        {
            ["en"] = "Pages:",
            ["sk"] = "Strany:",
            ["pl"] = "Strony:",
            ["de"] = "Seiten:",
            ["cs"] = "Strany:",
            ["ru"] = "Страницы:"
        },
        ["ScopeAll"] = new()
        {
            ["en"] = "All pages",
            ["sk"] = "Všetky strany",
            ["pl"] = "Wszystkie strony",
            ["de"] = "Alle Seiten",
            ["cs"] = "Všechny strany",
            ["ru"] = "Все страницы"
        },
        ["ScopeCurrent"] = new()
        {
            ["en"] = "Current page",
            ["sk"] = "Aktuálna strana",
            ["pl"] = "Bieżąca strona",
            ["de"] = "Aktuelle Seite",
            ["cs"] = "Aktuální strana",
            ["ru"] = "Текущая страница"
        },
        ["ScopeCustom"] = new()
        {
            ["en"] = "Custom range",
            ["sk"] = "Vlastný rozsah",
            ["pl"] = "Zakres własny",
            ["de"] = "Benutzerdefiniert",
            ["cs"] = "Vlastní rozsah",
            ["ru"] = "Диапазон"
        },
        ["PageRangeTooltip"] = new()
        {
            ["en"] = "Example: 1, 3-5, 8",
            ["sk"] = "Príklad: 1, 3-5, 8",
            ["pl"] = "Przykład: 1, 3-5, 8",
            ["de"] = "Beispiel: 1, 3-5, 8",
            ["cs"] = "Příklad: 1, 3-5, 8",
            ["ru"] = "Пример: 1, 3-5, 8"
        },
        ["CopyText"] = new()
        {
            ["en"] = "Copy Text",
            ["sk"] = "Kopírovať text",
            ["pl"] = "Kopiuj tekst",
            ["de"] = "Text kopieren",
            ["cs"] = "Kopírovat text",
            ["ru"] = "Копировать текст"
        },
        ["Clear"] = new()
        {
            ["en"] = "Clear",
            ["sk"] = "Vyčistiť",
            ["pl"] = "Wyczyść",
            ["de"] = "Leeren",
            ["cs"] = "Vymazat",
            ["ru"] = "Очистить"
        },
        ["LanguageLabel"] = new()
        {
            ["en"] = "UI:",
            ["sk"] = "Jazyk:",
            ["pl"] = "Język:",
            ["de"] = "Sprache:",
            ["cs"] = "Jazyk:",
            ["ru"] = "Язык:"
        },
        ["ApplyLanguage"] = new()
        {
            ["en"] = "Apply",
            ["sk"] = "Potvrdiť",
            ["pl"] = "Zastosuj",
            ["de"] = "Übernehmen",
            ["cs"] = "Potvrdit",
            ["ru"] = "Применить"
        },
        ["DarkTheme"] = new()
        {
            ["en"] = "Dark Theme",
            ["sk"] = "Tmavý režim",
            ["pl"] = "Ciemny motyw",
            ["de"] = "Dunkles Design",
            ["cs"] = "Tmavý režim",
            ["ru"] = "Тёмная тема"
        },
        ["LightTheme"] = new()
        {
            ["en"] = "Light Theme",
            ["sk"] = "Svetlý režim",
            ["pl"] = "Jasny motyw",
            ["de"] = "Helles Design",
            ["cs"] = "Světlý režim",
            ["ru"] = "Светлая тема"
        },
        ["NoFileLoaded"] = new()
        {
            ["en"] = "No file loaded (drag & drop JPG or PDF here)",
            ["sk"] = "Nie je načítaný žiadny súbor (potiahni JPG alebo PDF sem)",
            ["pl"] = "Brak pliku (przeciągnij i upuść JPG lub PDF tutaj)",
            ["de"] = "Keine Datei geladen (JPG oder PDF hierher ziehen)",
            ["cs"] = "Není načten žádný soubor (přetáhněte JPG nebo PDF sem)",
            ["ru"] = "Файл не загружен (перетащите JPG или PDF сюда)"
        },
        ["FitButtonFit"] = new()
        {
            ["en"] = "Fit (100%)",
            ["sk"] = "Prispôsobiť (100%)",
            ["pl"] = "Dopasuj (100%)",
            ["de"] = "Anpassen (100%)",
            ["cs"] = "Přizpůsobit (100%)",
            ["ru"] = "По экрану (100%)"
        },
        ["FitButtonResetFormat"] = new()
        {
            ["en"] = "Reset ({0}%)",
            ["sk"] = "Obnoviť ({0}%)",
            ["pl"] = "Resetuj ({0}%)",
            ["de"] = "Zurücksetzen ({0}%)",
            ["cs"] = "Obnovit ({0}%)",
            ["ru"] = "Сброс ({0}%)"
        },
        ["FitZoomTooltip"] = new()
        {
            ["en"] = "Reset zoom to fit screen (or use mouse wheel to zoom)",
            ["sk"] = "Obnoviť mierku na obrazovku (priblíženie kolieskom myši)",
            ["pl"] = "Dopasuj do ekranu (powiększenie kółkiem myszy)",
            ["de"] = "Auf Bildschirmgröße zurücksetzen (Zoom mit Mausrad)",
            ["cs"] = "Přizpůsobit obrazovce (přiblížení kolečkem myši)",
            ["ru"] = "По размеру экрана (масштаб колёсиком мыши)"
        },
        ["PrevPage"] = new()
        {
            ["en"] = "◀ Prev",
            ["sk"] = "◀ Predch.",
            ["pl"] = "◀ Poprz.",
            ["de"] = "◀ Zurück",
            ["cs"] = "◀ Předch.",
            ["ru"] = "◀ Назад"
        },
        ["NextPage"] = new()
        {
            ["en"] = "Next ▶",
            ["sk"] = "Ďalšia ▶",
            ["pl"] = "Nast. ▶",
            ["de"] = "Weiter ▶",
            ["cs"] = "Další ▶",
            ["ru"] = "Далее ▶"
        },
        ["PageIndicatorFormat"] = new()
        {
            ["en"] = "Page {0} / {1}",
            ["sk"] = "Strana {0} / {1}",
            ["pl"] = "Strona {0} / {1}",
            ["de"] = "Seite {0} / {1}",
            ["cs"] = "Strana {0} / {1}",
            ["ru"] = "Стр. {0} / {1}"
        },
        ["MarkdownPageHeaderFormat"] = new()
        {
            ["en"] = "## Page {0}",
            ["sk"] = "## Strana {0}",
            ["pl"] = "## Strona {0}",
            ["de"] = "## Seite {0}",
            ["cs"] = "## Strana {0}",
            ["ru"] = "## Страница {0}"
        },
        ["RecognizedTextHeader"] = new()
        {
            ["en"] = "Recognized Text (Markdown)",
            ["sk"] = "Rozpoznaný text (Markdown)",
            ["pl"] = "Rozpoznany tekst (Markdown)",
            ["de"] = "Erkannter Text (Markdown)",
            ["cs"] = "Rozpoznaný text (Markdown)",
            ["ru"] = "Распознанный текст (Markdown)"
        },
        ["MiniLogHeader"] = new()
        {
            ["en"] = "Mini Log",
            ["sk"] = "Mini Log",
            ["pl"] = "Mini Log",
            ["de"] = "Mini-Log",
            ["cs"] = "Mini Log",
            ["ru"] = "Мини-лог"
        },
        ["Initializing"] = new()
        {
            ["en"] = "Initializing...",
            ["sk"] = "Inicializácia...",
            ["pl"] = "Inicjalizacja...",
            ["de"] = "Initialisierung...",
            ["cs"] = "Inicializace...",
            ["ru"] = "Инициализация..."
        },
        ["CheckingCache"] = new()
        {
            ["en"] = "Checking .cache assets...",
            ["sk"] = "Kontrola súborov v .cache...",
            ["pl"] = "Sprawdzanie zasobów .cache...",
            ["de"] = "Prüfe .cache-Dateien...",
            ["cs"] = "Kontrola souborů v .cache...",
            ["ru"] = "Проверка файлов в .cache..."
        },
        ["QueryingLlamaRelease"] = new()
        {
            ["en"] = "Querying latest llama.cpp Windows CUDA release...",
            ["sk"] = "Vyhľadávam najnovšie vydanie llama.cpp pre Windows CUDA...",
            ["pl"] = "Sprawdzanie najnowszego wydania llama.cpp Windows CUDA...",
            ["de"] = "Suche neueste llama.cpp Windows-CUDA-Version...",
            ["cs"] = "Vyhledávám nejnovější vydání llama.cpp pro Windows CUDA...",
            ["ru"] = "Поиск последнего выпуска llama.cpp для Windows CUDA..."
        },
        ["DownloadingAssetFormat"] = new()
        {
            ["en"] = "Downloading {0}...",
            ["sk"] = "Sťahujem {0}...",
            ["pl"] = "Pobieranie {0}...",
            ["de"] = "Lade {0} herunter...",
            ["cs"] = "Stahuji {0}...",
            ["ru"] = "Скачивание {0}..."
        },
        ["DownloadingProgressKnownFormat"] = new()
        {
            ["en"] = "Downloading {0}: {1:F1} / {2:F1} MB ({3:F0}%)",
            ["sk"] = "Sťahujem {0}: {1:F1} / {2:F1} MB ({3:F0}%)",
            ["pl"] = "Pobieranie {0}: {1:F1} / {2:F1} MB ({3:F0}%)",
            ["de"] = "Lade {0} herunter: {1:F1} / {2:F1} MB ({3:F0}%)",
            ["cs"] = "Stahuji {0}: {1:F1} / {2:F1} MB ({3:F0}%)",
            ["ru"] = "Скачивание {0}: {1:F1} / {2:F1} МБ ({3:F0}%)"
        },
        ["DownloadingProgressUnknownFormat"] = new()
        {
            ["en"] = "Downloading {0}: {1:F1} MB",
            ["sk"] = "Sťahujem {0}: {1:F1} MB",
            ["pl"] = "Pobieranie {0}: {1:F1} MB",
            ["de"] = "Lade {0} herunter: {1:F1} MB",
            ["cs"] = "Stahuji {0}: {1:F1} MB",
            ["ru"] = "Скачивание {0}: {1:F1} МБ"
        },
        ["ExtractingArchiveFormat"] = new()
        {
            ["en"] = "Extracting {0}...",
            ["sk"] = "Rozbaľujem {0}...",
            ["pl"] = "Rozpakowywanie {0}...",
            ["de"] = "Entpacke {0}...",
            ["cs"] = "Rozbaluji {0}...",
            ["ru"] = "Распаковка {0}..."
        },
        ["CacheAssetsReady"] = new()
        {
            ["en"] = "All .cache assets are ready.",
            ["sk"] = "Všetky súbory v .cache sú pripravené.",
            ["pl"] = "Wszystkie zasoby .cache są gotowe.",
            ["de"] = "Alle .cache-Dateien sind bereit.",
            ["cs"] = "Všechny soubory v .cache jsou připraveny.",
            ["ru"] = "Все файлы в .cache готовы."
        },
        ["StartingLlamaServerFormat"] = new()
        {
            ["en"] = "Starting llama-server on port {0}...",
            ["sk"] = "Spúšťam llama-server na porte {0}...",
            ["pl"] = "Uruchamianie llama-server na porcie {0}...",
            ["de"] = "Starte llama-server auf Port {0}...",
            ["cs"] = "Spouštím llama-server na portu {0}...",
            ["ru"] = "Запуск llama-server на порту {0}..."
        },
        ["OcrEngineReady"] = new()
        {
            ["en"] = "OCR engine ready.",
            ["sk"] = "OCR engine je pripravený.",
            ["pl"] = "Silnik OCR gotowy.",
            ["de"] = "OCR-Engine bereit.",
            ["cs"] = "OCR engine je připraven.",
            ["ru"] = "Движок OCR готов."
        },
        ["Ready"] = new()
        {
            ["en"] = "Ready. Open or drag & drop a JPG or PDF file.",
            ["sk"] = "Pripravené. Otvor alebo potiahni JPG či PDF súbor.",
            ["pl"] = "Gotowe. Otwórz lub przeciągnij plik JPG lub PDF.",
            ["de"] = "Bereit. JPG- oder PDF-Datei öffnen oder hierher ziehen.",
            ["cs"] = "Připraveno. Otevřete nebo přetáhněte soubor JPG či PDF.",
            ["ru"] = "Готово. Откройте или перетащите файл JPG или PDF."
        },
        ["ReadyShort"] = new()
        {
            ["en"] = "Ready.",
            ["sk"] = "Pripravené.",
            ["pl"] = "Gotowe.",
            ["de"] = "Bereit.",
            ["cs"] = "Připraveno.",
            ["ru"] = "Готово."
        },
        ["Cleared"] = new()
        {
            ["en"] = "Cleared.",
            ["sk"] = "Vyčistené.",
            ["pl"] = "Wyczyszczono.",
            ["de"] = "Geleert.",
            ["cs"] = "Vymazáno.",
            ["ru"] = "Очищено."
        },
        ["InitCancelled"] = new()
        {
            ["en"] = "Initialization cancelled.",
            ["sk"] = "Inicializácia zrušená.",
            ["pl"] = "Anulowano inicjalizację.",
            ["de"] = "Initialisierung abgebrochen.",
            ["cs"] = "Inicializace zrušena.",
            ["ru"] = "Инициализация отменена."
        },
        ["LoadCancelled"] = new()
        {
            ["en"] = "Loading cancelled.",
            ["sk"] = "Načítanie zrušené.",
            ["pl"] = "Anulowano wczytywanie.",
            ["de"] = "Laden abgebrochen.",
            ["cs"] = "Načítání zrušeno.",
            ["ru"] = "Загрузка отменена."
        },
        ["SetupErrorTitle"] = new()
        {
            ["en"] = "MiniOCR Setup Error",
            ["sk"] = "Chyba nastavenia MiniOCR",
            ["pl"] = "Błąd konfiguracji MiniOCR",
            ["de"] = "MiniOCR-Einrichtungsfehler",
            ["cs"] = "Chyba nastavení MiniOCR",
            ["ru"] = "Ошибка настройки MiniOCR"
        },
        ["LoadErrorTitle"] = new()
        {
            ["en"] = "Load Error",
            ["sk"] = "Chyba načítania",
            ["pl"] = "Błąd wczytywania",
            ["de"] = "Ladefehler",
            ["cs"] = "Chyba načítání",
            ["ru"] = "Ошибка загрузки"
        },
        ["OcrErrorTitle"] = new()
        {
            ["en"] = "OCR Error",
            ["sk"] = "Chyba OCR",
            ["pl"] = "Błąd OCR",
            ["de"] = "OCR-Fehler",
            ["cs"] = "Chyba OCR",
            ["ru"] = "Ошибка OCR"
        },
        ["ClipboardErrorFormat"] = new()
        {
            ["en"] = "Could not copy to clipboard: {0}",
            ["sk"] = "Nepodarilo sa kopírovať do schránky: {0}",
            ["pl"] = "Nie udało się skopiować do schowka: {0}",
            ["de"] = "Kopieren in die Zwischenablage fehlgeschlagen: {0}",
            ["cs"] = "Nepodařilo se zkopírovat do schránky: {0}",
            ["ru"] = "Не удалось скопировать в буфер обмена: {0}"
        },
        ["InvalidPageSelectionTitle"] = new()
        {
            ["en"] = "Invalid Page Selection",
            ["sk"] = "Neplatný výber stránok",
            ["pl"] = "Nieprawidłowy wybór stron",
            ["de"] = "Ungültige Seitenauswahl",
            ["cs"] = "Neplatný výběr stran",
            ["ru"] = "Неверный выбор страниц"
        },
        ["LoadingFileFormat"] = new()
        {
            ["en"] = "Loading {0}...",
            ["sk"] = "Načítavam {0}...",
            ["pl"] = "Wczytywanie {0}...",
            ["de"] = "Lade {0}...",
            ["cs"] = "Načítání {0}...",
            ["ru"] = "Загрузка {0}..."
        },
        ["LoadedSinglePage"] = new()
        {
            ["en"] = "Loaded 1 page. Click Run OCR to recognize text.",
            ["sk"] = "Načítaná 1 strana. Klikni na Spustiť OCR.",
            ["pl"] = "Wczytano 1 stronę. Kliknij Uruchom OCR.",
            ["de"] = "1 Seite geladen. Klicken Sie auf OCR starten.",
            ["cs"] = "Načtena 1 strana. Klikněte na Spustit OCR.",
            ["ru"] = "Загружена 1 страница. Нажмите Запустить OCR."
        },
        ["LoadedMultiPageFormat"] = new()
        {
            ["en"] = "Loaded {0} pages. Select pages and click Run OCR.",
            ["sk"] = "Načítaných {0} strán. Vyber strany a klikni na Spustiť OCR.",
            ["pl"] = "Wczytano {0} stron. Wybierz strony i kliknij Uruchom OCR.",
            ["de"] = "{0} Seiten geladen. Seiten wählen und OCR starten.",
            ["cs"] = "Načteno {0} stran. Vyberte strany a klikněte na Spustit OCR.",
            ["ru"] = "Загружено страниц: {0}. Выберите страницы и нажмите Запустить OCR."
        },
        ["PreparingOcr"] = new()
        {
            ["en"] = "Preparing OCR...",
            ["sk"] = "Pripravujem OCR...",
            ["pl"] = "Przygotowywanie OCR...",
            ["de"] = "OCR wird vorbereitet...",
            ["cs"] = "Příprava OCR...",
            ["ru"] = "Подготовка OCR..."
        },
        ["RecognizingVisionEvalFormat"] = new()
        {
            ["en"] = "Recognizing page {0} ({1} of {2}) — analyzing image on GPU...",
            ["sk"] = "Rozpoznávam stranu {0} ({1} z {2}) — analýza obrazu na GPU...",
            ["pl"] = "Rozpoznawanie strony {0} ({1} z {2}) — analiza obrazu na GPU...",
            ["de"] = "Erkenne Seite {0} ({1} von {2}) — Bildanalyse auf GPU...",
            ["cs"] = "Rozpoznávám stranu {0} ({1} z {2}) — analýza obrazu na GPU...",
            ["ru"] = "Распознавание стр. {0} ({1} из {2}) — анализ изображения на GPU..."
        },
        ["RecognizingStreamingFormat"] = new()
        {
            ["en"] = "Recognizing page {0} ({1} of {2}) — streaming: {3} chars ({4:F1}s)",
            ["sk"] = "Rozpoznávam stranu {0} ({1} z {2}) — stream: {3} znakov ({4:F1}s)",
            ["pl"] = "Rozpoznawanie strony {0} ({1} z {2}) — strumień: {3} znaków ({4:F1}s)",
            ["de"] = "Erkenne Seite {0} ({1} von {2}) — Stream: {3} Zeichen ({4:F1}s)",
            ["cs"] = "Rozpoznávám stranu {0} ({1} z {2}) — stream: {3} znaků ({4:F1}s)",
            ["ru"] = "Распознавание стр. {0} ({1} из {2}) — поток: {3} симв. ({4:F1}с)"
        },
        ["OcrCompletedFormat"] = new()
        {
            ["en"] = "OCR completed ({0} page(s) in {1:F1}s).",
            ["sk"] = "OCR dokončené ({0} strán za {1:F1}s).",
            ["pl"] = "OCR zakończone ({0} stron w {1:F1}s).",
            ["de"] = "OCR abgeschlossen ({0} Seite(n) in {1:F1}s).",
            ["cs"] = "OCR dokončeno ({0} stran za {1:F1}s).",
            ["ru"] = "OCR завершено (стр.: {0} за {1:F1}с)."
        },
        ["OcrCancelled"] = new()
        {
            ["en"] = "OCR cancelled.",
            ["sk"] = "OCR zrušené.",
            ["pl"] = "Anulowano OCR.",
            ["de"] = "OCR abgebrochen.",
            ["cs"] = "OCR zrušeno.",
            ["ru"] = "OCR отменён."
        },
        ["CopiedToClipboard"] = new()
        {
            ["en"] = "Copied recognized text to clipboard.",
            ["sk"] = "Rozpoznaný text bol skopírovaný do schránky.",
            ["pl"] = "Skopiowano rozpoznany tekst do schowka.",
            ["de"] = "Erkannter Text in die Zwischenablage kopiert.",
            ["cs"] = "Rozpoznaný text byl zkopírován do schránky.",
            ["ru"] = "Распознанный текст скопирован в буфер обмена."
        },
        ["EnterPageRange"] = new()
        {
            ["en"] = "Enter a page number or range (for example: 1, 3-5).",
            ["sk"] = "Zadaj číslo strany alebo rozsah (napr. 1, 3-5).",
            ["pl"] = "Podaj numer strony lub zakres (np. 1, 3-5).",
            ["de"] = "Seitenzahl oder Bereich eingeben (z. B. 1, 3-5).",
            ["cs"] = "Zadejte číslo strany nebo rozsah (např. 1, 3-5).",
            ["ru"] = "Введите номер страницы или диапазон (например: 1, 3-5)."
        },
        ["InvalidPageRangeFormat"] = new()
        {
            ["en"] = "Invalid page range '{0}'. Valid pages: 1-{1}.",
            ["sk"] = "Neplatný rozsah strán '{0}'. Platné strany: 1-{1}.",
            ["pl"] = "Nieprawidłowy zakres stron '{0}'. Poprawne strony: 1-{1}.",
            ["de"] = "Ungültiger Seitenbereich '{0}'. Gültig: 1-{1}.",
            ["cs"] = "Neplatný rozsah stran '{0}'. Platné strany: 1-{1}.",
            ["ru"] = "Неверный диапазон '{0}'. Допустимые страницы: 1-{1}."
        },
        ["InvalidPageNumberFormat"] = new()
        {
            ["en"] = "Invalid page number '{0}'. Valid pages: 1-{1}.",
            ["sk"] = "Neplatné číslo strany '{0}'. Platné strany: 1-{1}.",
            ["pl"] = "Nieprawidłowy numer strony '{0}'. Poprawne strony: 1-{1}.",
            ["de"] = "Ungültige Seitenzahl '{0}'. Gültig: 1-{1}.",
            ["cs"] = "Neplatné číslo strany '{0}'. Platné strany: 1-{1}.",
            ["ru"] = "Неверный номер страницы '{0}'. Допустимые страницы: 1-{1}."
        },
        ["NoValidPages"] = new()
        {
            ["en"] = "No valid pages selected.",
            ["sk"] = "Nie sú vybrané žiadne platné strany.",
            ["pl"] = "Nie wybrano prawidłowych stron.",
            ["de"] = "Keine gültigen Seiten ausgewählt.",
            ["cs"] = "Nejsou vybrány žádné platné strany.",
            ["ru"] = "Не выбраны допустимые страницы."
        },
        ["OpenFileDialogTitle"] = new()
        {
            ["en"] = "Select a scanned image or PDF",
            ["sk"] = "Vyber naskenovaný obrázok alebo PDF",
            ["pl"] = "Wybierz zeskanowany obraz lub PDF",
            ["de"] = "Gescanntes Bild oder PDF auswählen",
            ["cs"] = "Vyberte naskenovaný obrázek nebo PDF",
            ["ru"] = "Выберите скан или PDF-файл"
        },
        ["OpenFileDialogFilter"] = new()
        {
            ["en"] = "Supported Files (*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.pdf)|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.pdf|Images (*.jpg;*.jpeg;*.png;*.bmp;*.webp)|*.jpg;*.jpeg;*.png;*.bmp;*.webp|PDF Documents (*.pdf)|*.pdf|All Files (*.*)|*.*",
            ["sk"] = "Podporované súbory (*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.pdf)|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.pdf|Obrázky (*.jpg;*.jpeg;*.png;*.bmp;*.webp)|*.jpg;*.jpeg;*.png;*.bmp;*.webp|Dokumenty PDF (*.pdf)|*.pdf|Všetky súbory (*.*)|*.*",
            ["pl"] = "Obsługiwane pliki (*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.pdf)|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.pdf|Obrazy (*.jpg;*.jpeg;*.png;*.bmp;*.webp)|*.jpg;*.jpeg;*.png;*.bmp;*.webp|Dokumenty PDF (*.pdf)|*.pdf|Wszystkie pliki (*.*)|*.*",
            ["de"] = "Unterstützte Dateien (*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.pdf)|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.pdf|Bilder (*.jpg;*.jpeg;*.png;*.bmp;*.webp)|*.jpg;*.jpeg;*.png;*.bmp;*.webp|PDF-Dokumente (*.pdf)|*.pdf|Alle Dateien (*.*)|*.*",
            ["cs"] = "Podporované soubory (*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.pdf)|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.pdf|Obrázky (*.jpg;*.jpeg;*.png;*.bmp;*.webp)|*.jpg;*.jpeg;*.png;*.bmp;*.webp|Dokumenty PDF (*.pdf)|*.pdf|Všechny soubory (*.*)|*.*",
            ["ru"] = "Поддерживаемые файлы (*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.pdf)|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.pdf|Изображения (*.jpg;*.jpeg;*.png;*.bmp;*.webp)|*.jpg;*.jpeg;*.png;*.bmp;*.webp|Документы PDF (*.pdf)|*.pdf|Все файлы (*.*)|*.*"
        }
    };

    private readonly string _settingsFilePath;
    public string CurrentLanguage { get; private set; } = DefaultLanguageCode;

    public LocalizationService(string cacheDirectory)
    {
        _settingsFilePath = Path.Combine(cacheDirectory, "ui-language.txt");
        LoadSavedLanguage();
    }

    public void SetLanguage(string languageCode)
    {
        if (SupportedLanguageCodes.Contains(languageCode))
        {
            CurrentLanguage = languageCode;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_settingsFilePath)!);
                File.WriteAllText(_settingsFilePath, CurrentLanguage);
            }
            catch
            {
                // Ignore persistence errors if directory is read-only.
            }
        }
    }

    public string Get(string key)
    {
        if (Translations.TryGetValue(key, out var map))
        {
            if (map.TryGetValue(CurrentLanguage, out var value))
            {
                return value;
            }
            if (map.TryGetValue(DefaultLanguageCode, out var fallback))
            {
                return fallback;
            }
        }
        return key;
    }

    public string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    private void LoadSavedLanguage()
    {
        try
        {
            if (File.Exists(_settingsFilePath))
            {
                var code = File.ReadAllText(_settingsFilePath).Trim();
                if (SupportedLanguageCodes.Contains(code))
                {
                    CurrentLanguage = code;
                }
            }
        }
        catch
        {
            CurrentLanguage = DefaultLanguageCode;
        }
    }
}
