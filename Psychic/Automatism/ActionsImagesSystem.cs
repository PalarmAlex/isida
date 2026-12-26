using ISIDA.Common;
using ISIDA.Reflexes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Threading;

namespace ISIDA.Psychic.Automatism
{
  /// <summary>
  /// Система образов действий симбионта или оператора
  /// </summary>
  public sealed class ActionsImagesSystem : IDisposable
  {
    private readonly ReaderWriterLockSlim _lock = new ReaderWriterLockSlim();
    private bool _disposed = false;
    private readonly string _psychicDataPath;

    #region Инициализация

    private static ActionsImagesSystem _instance;

    /// <summary>
    /// Глобальный экземпляр системы образов действий. Должен быть инициализирован через InitializeInstance()
    /// </summary>
    public static ActionsImagesSystem Instance => _instance ??
        throw new InvalidOperationException("ActionsImagesSystem не инициализирован. Вызовите InitializeInstance().");

    /// <summary>
    /// Флаг инициализации класса
    /// </summary>
    public static bool IsInitialized => _instance != null;

    /// <summary>
    /// Инициализирует глобальный экземпляр системы образов действий
    /// </summary>
    /// <param name="dataFolderPath">Путь к корню каталога <c>Data</c></param>
    /// <exception cref="InvalidOperationException">Выбрасывается, если система уже была инициализирована ранее</exception>
    public static void InitializeInstance(string dataFolderPath = null)
    {
      if (_instance != null)
        throw new InvalidOperationException("ActionsImagesSystem уже инициализирован.");

      _instance = new ActionsImagesSystem(dataFolderPath);
    }

    private ActionsImagesSystem(string dataFolderPath = null)
    {
      _psychicDataPath = IsidaDataPaths.ResolvePsychicSubmoduleFolder(dataFolderPath, "Automatism");

      try
      {
        EnsureDataDirectory();
        LoadActionsImages();
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
        throw;
      }
    }

    #endregion

    #region Константы и структуры

    private const string ActionsImagesFileName = "action_images";
    private const int PrefixActionIdValue = 10000000; // если ID действия больше prefixActionIdValue, то это цепочка действий

    /// <summary>ID настроения «Учитель» на пульте — включает sticky <see cref="AppGlobalState.TeachingMode"/>.</summary>
    public const int TeacherMoodId = 4;
    private static readonly Dictionary<int, (string Description, bool IsThreatening)> _toneDictionary =
      new Dictionary<int, (string, bool)>
      {
        {-1, ("Вялый", false)},
        {0, ("Нормальный", false)},
        {1, ("Повышенный", true)} // Угрожающий тон
      };
    private static readonly Dictionary<int, (string Description, bool IsThreatening)> _moodDictionary =
      new Dictionary<int, (string, bool)>
      {
        {0, ("Нормальное", false)},
        {1, ("Хорошее", false)},
        {2, ("Плохое", true)},        // Плохое настроение - может быть угрожающим
        {3, ("Игривое", false)},
        {4, ("Учитель", false)},
        {5, ("Агрессивное", true)},   // Агрессивное настроение - угрожающее
        {6, ("Защитное", false)},     // Защитное - не угроза, а реакция на угрозу
        {7, ("Протест", true)}        // Протест - может быть угрожающим
      };

    /// <summary>
    /// Образ действий оператора или симбионта ИИ
    /// </summary>
    public class ActionsImage
    {
      /// <summary>
      /// Идентификатор образа
      /// </summary>
      public int Id { get; set; }

      /// <summary>
      /// Тип образа: 0 - объективное действие, 1 - субъективное предположение
      /// </summary>
      /// <remarks>
      /// Метка о том, что действия является объективным Стимулом (реально воспринятым из Пульта)
      /// или реально выполненным действием (предположение, Правило из сновидения)
      /// </remarks>
      public int Kind { get; set; }

      /// <summary>
      /// Массив ID действий с Пульта или Ответного действия
      /// </summary>
      public List<int> ActIdList { get; set; } = new List<int>();

      /// <summary>
      /// Массив ID фраз (DetectedUnicumPhraseID)
      /// </summary>
      public List<int> PhraseIdList { get; set; } = new List<int>();

      /// <summary>
      /// Массив ID паттернов команды (CommandChannel PhraseTree)
      /// </summary>
      public List<int> CommandPatternIdList { get; set; } = new List<int>();

      /// <summary>
      /// ID тона сообщения с Пульта или Ответного действия
      /// </summary>
      public int ToneId { get; set; }

      /// <summary>
      /// ID настроения при передаче фразы с Пульта или Ответного действия
      /// </summary>
      public int MoodId { get; set; }

      /// <summary>
      /// Код зрительного канала сцены при стимуле/ответе (<see cref="AgentVisualColor"/>). 0 — белый (нейтральный).
      /// </summary>
      public int VisualColorId { get; set; }

      /// <summary>
      /// ID узла CadOp-фразы (<c>CadOpPhrases</c>) — отдельное поле CAD-канала (PLAN-4 D21).
      /// <see cref="PhraseIdList"/> остаётся чисто вербальным: ID вербального и CAD-деревьев —
      /// разные пространства, класть CAD-узел в <see cref="PhraseIdList"/> нельзя. 0 — CAD-фраза не задана.
      /// </summary>
      public int CadPhraseId { get; set; }

      /// <summary>
      /// Параметры моторного действия (ключ → значение).
      /// <para>
      /// Используются для передачи параметров в среду-хост (Velum, AIStudio)
      /// при исполнении рецепта. Пустой словарь означает отсутствие параметров.
      /// </para>
      /// </summary>
      public Dictionary<string, string> Params { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    #endregion

    #region Методы для ToneId и MoodId

    /// <summary>
    /// Получает текстовое описание тона по его ID
    /// </summary>
    /// <param name="toneId">ID тона</param>
    /// <returns>Текстовое описание тона или пустую строку, если не найден</returns>
    public static string GetToneText(int toneId)
    {
      return _toneDictionary.TryGetValue(toneId, out var toneInfo)
          ? toneInfo.Description
          : string.Empty;
    }

    /// <summary>
    /// Получает текстовое описание настроения по его ID
    /// </summary>
    /// <param name="moodId">ID настроения</param>
    /// <returns>Текстовое описание настроения или пустую строку, если не найден</returns>
    public static string GetMoodText(int moodId)
    {
      return _moodDictionary.TryGetValue(moodId, out var moodInfo)
          ? moodInfo.Description
          : string.Empty;
    }

    /// <summary>
    /// Получает список всех доступных тонов в формате ключ-значение
    /// </summary>
    /// <returns>Словарь тонов (ID -> Описание)</returns>
    public static Dictionary<int, string> GetToneList()
    {
      return _toneDictionary.ToDictionary(
          kvp => kvp.Key,
          kvp => kvp.Value.Description);
    }

    /// <summary>
    /// Получает список всех доступных настроений в формате ключ-значение
    /// </summary>
    /// <returns>Словарь настроений (ID -> Описание)</returns>
    public static Dictionary<int, string> GetMoodList()
    {
      return _moodDictionary.ToDictionary(
          kvp => kvp.Key,
          kvp => kvp.Value.Description);
    }

    /// <summary>
    /// Проверяет, существует ли тон с указанным ID
    /// </summary>
    /// <param name="toneId">ID тона для проверки</param>
    /// <returns>True, если тон существует</returns>
    public static bool IsValidToneId(int toneId)
    {
      return _toneDictionary.ContainsKey(toneId);
    }

    /// <summary>
    /// Проверяет, существует ли настроение с указанным ID
    /// </summary>
    /// <param name="moodId">ID настроения для проверки</param>
    /// <returns>True, если настроение существует</returns>
    public static bool IsValidMoodId(int moodId)
    {
      return _moodDictionary.ContainsKey(moodId);
    }

    private static readonly HashSet<char> HiddenCharsToRemove = new HashSet<char>
    {
      '\uFEFF', '\u200B', '\u200C', '\u200D', '\u200E', '\u200F', '\u2060', '\u00A0', '\u2028', '\u2029'
    };

    /// <summary>
    /// Нормализует строку для сравнения: удаление невидимых символов (BOM, zero-width и т.п.), Trim.
    /// </summary>
    private static string NormalizeTextForMatch(string text)
    {
      if (string.IsNullOrWhiteSpace(text))
        return string.Empty;
      var normalized = new string(text.Where(c => !HiddenCharsToRemove.Contains(c)).ToArray());
      return normalized.Trim();
    }

    /// <summary>
    /// Получает ID тона по текстовому обозначению (строгое совпадение без учёта регистра).
    /// Допустимые значения: Вялый, Нормальный, Повышенный. Входная строка нормализуется (невидимые символы удаляются).
    /// </summary>
    /// <param name="text">Текстовое обозначение тона (без учёта регистра)</param>
    /// <returns>ID тона или 0, если не найден (нормальный по умолчанию)</returns>
    public static int GetToneIdByText(string text)
    {
      return TryGetToneIdByText(text, out int id) ? id : 0;
    }

    /// <summary>
    /// Пытается получить ID тона по тексту. Отличает «не найден» от «Нормальный» (id=0).
    /// </summary>
    public static bool TryGetToneIdByText(string text, out int toneId)
    {
      toneId = 0;
      if (string.IsNullOrWhiteSpace(text))
        return false;
      var key = NormalizeTextForMatch(text);
      if (string.IsNullOrEmpty(key))
        return false;
      foreach (var kvp in _toneDictionary)
      {
        if (string.Equals(kvp.Value.Description, key, StringComparison.OrdinalIgnoreCase))
        {
          toneId = kvp.Key;
          return true;
        }
      }
      return false;
    }

    /// <summary>
    /// Получает ID настроения по текстовому обозначению (строгое совпадение без учёта регистра).
    /// Допустимые значения: Нормальное, Хорошее, Плохое, Игривое, Учитель, Агрессивное, Защитное, Протест. Входная строка нормализуется.
    /// </summary>
    /// <param name="text">Текстовое обозначение настроения (без учёта регистра)</param>
    /// <returns>ID настроения или 0, если не найден (нормальное по умолчанию)</returns>
    public static int GetMoodIdByText(string text)
    {
      return TryGetMoodIdByText(text, out int id) ? id : 0;
    }

    /// <summary>
    /// Пытается получить ID настроения по тексту. Отличает «не найден» от «Нормальное» (id=0).
    /// </summary>
    public static bool TryGetMoodIdByText(string text, out int moodId)
    {
      moodId = 0;
      if (string.IsNullOrWhiteSpace(text))
        return false;
      var key = NormalizeTextForMatch(text);
      if (string.IsNullOrEmpty(key))
        return false;
      foreach (var kvp in _moodDictionary)
      {
        if (string.Equals(kvp.Value.Description, key, StringComparison.OrdinalIgnoreCase))
        {
          moodId = kvp.Key;
          return true;
        }
      }
      return false;
    }

    /// <summary>
    /// Получает полную информацию о тоне
    /// </summary>
    public static (string Description, bool IsThreatening) GetToneInfo(int toneId)
    {
      return _toneDictionary.TryGetValue(toneId, out var info)
          ? info
          : (string.Empty, false);
    }

    /// <summary>
    /// Получает полную информацию о настроении
    /// </summary>
    public static (string Description, bool IsThreatening) GetMoodInfo(int moodId)
    {
      return _moodDictionary.TryGetValue(moodId, out var info)
          ? info
          : (string.Empty, false);
    }

    #endregion

    #region Методы для проверки угрозы

    /// <summary>
    /// Проверяет, является ли тон угрожающим
    /// </summary>
    /// <param name="toneId">ID тона для проверки</param>
    /// <returns>True, если тон угрожающий</returns>
    public static bool IsToneThreatening(int toneId)
    {
      return _toneDictionary.TryGetValue(toneId, out var toneInfo)
          ? toneInfo.IsThreatening
          : false;
    }

    /// <summary>
    /// Проверяет, является ли настроение угрожающим
    /// </summary>
    /// <param name="moodId">ID настроения для проверки</param>
    /// <returns>True, если настроение угрожающее</returns>
    public static bool IsMoodThreatening(int moodId)
    {
      return _moodDictionary.TryGetValue(moodId, out var moodInfo)
          ? moodInfo.IsThreatening
          : false;
    }

    /// <summary>
    /// Проверяет, содержит ли комбинация тона и настроения угрозу
    /// </summary>
    /// <param name="toneId">ID тона</param>
    /// <param name="moodId">ID настроения</param>
    /// <returns>True, если есть угроза в тоне или настроении</returns>
    public static bool HasThreat(int toneId, int moodId)
    {
      return IsToneThreatening(toneId) || IsMoodThreatening(moodId);
    }

    /// <summary>
    /// Получает уровень угрозы на основе тона и настроения
    /// </summary>
    /// <param name="toneId">ID тона</param>
    /// <param name="moodId">ID настроения</param>
    /// <returns>Уровень угрозы: 0 - нет угрозы, 1 - низкая, 2 - высокая</returns>
    public static int GetThreatLevel(int toneId, int moodId)
    {
      bool toneThreat = IsToneThreatening(toneId);
      bool moodThreat = IsMoodThreatening(moodId);

      if (toneThreat && moodThreat) return 2; // Высокая угроза
      if (toneThreat || moodThreat) return 1; // Низкая угроза
      return 0; // Нет угрозы
    }

    /// <summary>
    /// Получает рекомендацию по реакции на комбинацию тона и настроения
    /// </summary>
    public static string GetThreatReactionAdvice(int toneId, int moodId)
    {
      int threatLevel = GetThreatLevel(toneId, moodId);
      string result = "";

      switch (threatLevel)
      {
        case 1:
          result = "Обнаружена потенциальная угроза. Рекомендуется осторожность.";
          break;
        case 2:
          result = "Высокая угроза! Рекомендуется немедленная защитная реакция.";
          break;
        default:
          result = "Угрозы не обнаружено. Безопасное взаимодействие.";
          break;
      }

      return result;
    }

    #endregion


    #region Поля и свойства

    private readonly Dictionary<int, ActionsImage> _actionsImages = new Dictionary<int, ActionsImage>();
    private int _lastActionsImageId = 0;

    /// <summary>
    /// Быстрый поиск по ключу (kind, toneId, moodId, actIdList, phraseIdList) для проверки уникальности (O(1)).
    /// </summary>
    private readonly Dictionary<string, int> _unicumActionsImageKeyToId = new Dictionary<string, int>();

    /// <summary>
    /// Флаг распознавания фразы из активации дерева автоматизмов
    /// </summary>
    private bool _isUnrecognizedPhraseFromAtmtzmTreeActivation = false;

    #endregion

    #region Управление образами действий

    /// <summary>
    /// Возвращает список всех образов действий
    /// </summary>
    /// <returns>Копия списка образов действий</returns>
    public List<ActionsImage> GetAllActionsImagesList()
    {
      _lock.EnterReadLock();
      try
      {
        return _actionsImages.Values.ToList();
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Получить образ действия по ID
    /// </summary>
    /// <param name="id">ID образа действия</param>
    /// <returns>Образ действия или null, если не найден</returns>
    public ActionsImage GetActionsImage(int id)
    {
      _lock.EnterReadLock();
      try
      {
        return _actionsImages.TryGetValue(id, out var image) ? image : null;
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    private (int Id, ActionsImage Image) CreateActionsImageCore(
    int id, // 0 для автоинкремента
    int kind,
    List<int> actIdList,
    List<int> phraseIdList,
    List<int> commandPatternIdList,
    int toneId,
    int moodId,
    int visualColorId,
    bool checkUnicum,
    Dictionary<string, string> @params = null,
    bool allowEmptyLists = false,
    int cadPhraseId = 0)
    {
      if (!AgentVisualColor.IsValidCode(visualColorId))
        visualColorId = AgentVisualColor.White;

      bool hasAct = actIdList != null && actIdList.Count > 0;
      bool hasPhrase = phraseIdList != null && phraseIdList.Count > 0 && !_isUnrecognizedPhraseFromAtmtzmTreeActivation;
      bool hasCommand = commandPatternIdList != null && commandPatternIdList.Count > 0;
      if (!allowEmptyLists && !hasAct && !hasPhrase && !hasCommand)
        return (0, null);

      if (checkUnicum)
      {
        var existing = CheckUnicumActionsImageNoLock(kind, actIdList, phraseIdList, commandPatternIdList, toneId, moodId, visualColorId, @params);
        if (existing.Image != null)
          return existing;
      }

      int newId = id;
      if (id == 0)
        newId = ++_lastActionsImageId;
      else if (_lastActionsImageId < id)
        _lastActionsImageId = id;

      // Создание объекта
      var image = new ActionsImage
      {
        Id = newId,
        Kind = kind,
        ActIdList = actIdList?.ToList() ?? new List<int>(),
        PhraseIdList = phraseIdList?.ToList() ?? new List<int>(),
        CommandPatternIdList = commandPatternIdList?.ToList() ?? new List<int>(),
        ToneId = toneId,
        MoodId = moodId,
        VisualColorId = visualColorId,
        CadPhraseId = cadPhraseId,
        Params = @params != null ? new Dictionary<string, string>(@params, StringComparer.OrdinalIgnoreCase) : new Dictionary<string, string>()
      };

      _actionsImages[newId] = image;
      _unicumActionsImageKeyToId[ActionsImageUnicumKey(kind, actIdList, phraseIdList, commandPatternIdList, toneId, moodId, visualColorId, @params)] = newId;
      if (checkUnicum)
        Logger.Info($"Создан новый образ ID={newId}");

      return (newId, image);
    }

    private static string ActionsImageUnicumKey(int kind, List<int> actIdList, List<int> phraseIdList, List<int> commandPatternIdList, int toneId, int moodId, int visualColorId, Dictionary<string, string> @params = null)
    {
      string actKey = actIdList == null || actIdList.Count == 0 ? "" : string.Join(",", actIdList.OrderBy(x => x));
      string phraseKey = phraseIdList == null || phraseIdList.Count == 0 ? "" : string.Join(",", phraseIdList.OrderBy(x => x));
      string commandKey = commandPatternIdList == null || commandPatternIdList.Count == 0 ? "" : string.Join(",", commandPatternIdList.OrderBy(x => x));
      // Параметры входят в ключ: разные значения → разные образы (эпизодическая память различает сценарии).
      // Пустой/отсутствующий словарь → пустой сегмент, ключ совпадает со старым (обратная совместимость).
      string paramsKey = @params == null || @params.Count == 0
          ? ""
          : string.Join(",", @params.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => kv.Key + "=" + kv.Value));
      return $"{kind}_{toneId}_{moodId}_{visualColorId}_{actKey}_{phraseKey}_{commandKey}_{paramsKey}";
    }

    /// <summary>
    /// Создать новый образ действий или возвратить существующий
    /// </summary>
    /// <param name="kind">Тип: 0 - объективное действие, 1 - субъективное предположение</param>
    /// <param name="actIdList">Массив ID действий</param>
    /// <param name="phraseIdList">Массив ID фраз</param>
    /// <param name="commandPatternIdList">Массив ID паттернов команды</param>
    /// <param name="toneId">ID тона</param>
    /// <param name="moodId">ID настроения</param>
    /// <param name="visualColorId">Код зрительного канала (<see cref="AgentVisualColor"/>)</param>
    /// <param name="checkUnicum">Проверять уникальность</param>
    /// <returns>ID образа и сам образ</returns>
    internal (int Id, ActionsImage Image) CreateNewActionsImage(
        int kind,
        List<int> actIdList,
        List<int> phraseIdList,
        int toneId,
        int moodId,
        bool checkUnicum,
        int visualColorId = 0,
        List<int> commandPatternIdList = null)
    {
      if (!AgentVisualColor.IsValidCode(visualColorId))
        visualColorId = AgentVisualColor.White;

      _lock.EnterUpgradeableReadLock();
      try
      {
        if (checkUnicum)
        {
          var existing = CheckUnicumActionsImageNoLock(kind, actIdList, phraseIdList, commandPatternIdList, toneId, moodId, visualColorId);
          if (existing.Image != null)
            return existing;
        }

        _lock.EnterWriteLock();
        try
        {
          return CreateActionsImageCore(0, kind, actIdList, phraseIdList, commandPatternIdList, toneId, moodId, visualColorId, false);
        }
        finally
        {
          _lock.ExitWriteLock();
        }
      }
      finally
      {
        _lock.ExitUpgradeableReadLock();
      }
    }

    /// <summary>
    /// Создать образ рецепта для завершённой CAD-сессии (публичный API для Velum, §3.7 ТЗ).
    /// Создаёт <see cref="ActionsImage"/> с переданными <c>Params</c> (sessionId, token_sequence,
    /// fingerprint) и возвращает его Id. Если образ с таким же ключом (включая Params) уже
    /// существует — возвращает существующий.
    /// </summary>
    /// <param name="sessionId">Уникальный идентификатор CAD-сессии (ключ образа).</param>
    /// <param name="tokenSequence">Токен-последовательность сессии (короткая строка или хэш).</param>
    /// <param name="fingerprint">Отпечаток геометрии после последней операции.</param>
    /// <param name="checkUnicum">Проверять уникальность образа (по умолчанию — да).</param>
    /// <returns>
    /// Кортеж (Id, Image): Id — уникальный идентификатор образа в движке;
    /// Image — созданный или существующий образ рецепта (null при пустом sessionId).
    /// </returns>
    /// <remarks>
    /// Метод не использует <c>*.Instance</c> внутри логики (§9 AGENTS.md).
    /// Params входят в ключ уникальности, поэтому разные sessionId дают разные образы.
    /// CAD-паттерны НЕ кладутся в CommandPatternIdList (§3.7 ТЗ).
    /// </remarks>
    public (int Id, ActionsImage Image) CreateRecipeImage(
        string sessionId,
        string tokenSequence,
        string fingerprint,
        bool checkUnicum = true)
    {
      if (string.IsNullOrEmpty(sessionId))
        return (0, null);

      var @params = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
      @params["sessionId"] = SanitizeRecipeParamValue(sessionId);
      if (!string.IsNullOrEmpty(tokenSequence))
        @params["token_sequence"] = SanitizeRecipeParamValue(tokenSequence);
      if (!string.IsNullOrEmpty(fingerprint))
        @params["fingerprint"] = SanitizeRecipeParamValue(fingerprint);

      // kind=0 — объективное действие; actIdList пуст (CAD-сессия без ID действий);
      // phraseIdList пуст (CAD-паттерны не в PerceptionImage, §2.3);
      // commandPatternIdList пуст (§3.7: CAD-паттерны не в CommandPatternIdList).
      return CreateRecipeImageCore(0, null, null, null, 0, 0, AgentVisualColor.White, checkUnicum, @params);
    }

    /// <summary>
    /// Создать образ звена CadOps-цепочки — рецепт дельты сегмента учебной сессии
    /// (ТЗ CadOps, ревизия 6.5, R10: контракт слайсинга). В отличие от образа сессии
    /// (<see cref="CreateRecipeImage"/>) содержит границы слайса: <c>seq_from</c>,
    /// <c>seq_to</c> и эталон <c>fingerprint_after</c> последней записи слайса.
    /// </summary>
    /// <param name="sessionId">Идентификатор CAD-сессии (ключ образа).</param>
    /// <param name="tokenSequence">Токен-последовательность звена (пусто — ключ не пишется).</param>
    /// <param name="fingerprintAfter">Эталон геометрии после звена (пусто — ключ не пишется).</param>
    /// <param name="seqFrom">Первая операция слайса (включительно).</param>
    /// <param name="seqTo">Последняя операция слайса (включительно).</param>
    /// <param name="checkUnicum">Проверять уникальность образа (по умолчанию — да).</param>
    /// <returns>
    /// Кортеж (Id, Image): Id — идентификатор образа звена; 0 при некорректных границах слайса.
    /// </returns>
    /// <remarks>
    /// Метод не использует <c>*.Instance</c> внутри логики (§9 AGENTS.md). Границы слайса
    /// входят в ключ уникальности (<c>Params</c> участвуют в <c>ActionsImageUnicumKey</c>),
    /// поэтому разные сегменты одной сессии дают разные образы.
    /// </remarks>
    public (int Id, ActionsImage Image) CreateDeltaRecipeImage(
        string sessionId,
        string tokenSequence,
        string fingerprintAfter,
        int seqFrom,
        int seqTo,
        bool checkUnicum = true)
    {
      if (string.IsNullOrEmpty(sessionId) || seqFrom <= 0 || seqTo < seqFrom)
        return (0, null);

      var @params = CadOpsLinkContract.BuildLinkParams(
          sessionId,
          tokenSequence,
          fingerprintAfter,
          seqFrom,
          seqTo);

      // Как и у образа сессии: ни моторных действий, ни фраз, ни командных паттернов —
      // хост узнаёт о звене по Params (CAD-слайс), см. CadOpsLinkContract.
      return CreateRecipeImageCore(0, null, null, null, 0, 0, AgentVisualColor.White, checkUnicum, @params);
    }

    /// <summary>
    /// Привести значение параметра образа рецепта к формату <c>Params</c>: формат
    /// персистенции <c>key=value;key=value</c> использует <c>;</c> как разделитель без
    /// экранирования (§3.7 ТЗ), поэтому <c>;</c> в значении заменяется на <c>,</c>.
    /// </summary>
    /// <param name="value">Значение параметра (sessionId, token_sequence, fingerprint).</param>
    /// <returns>Значение без символов <c>;</c>; <c>=</c> сохраняется.</returns>
    private static string SanitizeRecipeParamValue(string value)
    {
      return string.IsNullOrEmpty(value) ? string.Empty : value.Replace(';', ',');
    }

    /// <summary>
    /// Создать образ рецепта с полным набором параметров (внутренний вызов с блокировкой).
    /// </summary>
    /// <param name="kind">Тип образа.</param>
    /// <param name="actIdList">Список ID действий.</param>
    /// <param name="phraseIdList">Список ID фраз.</param>
    /// <param name="commandPatternIdList">Список ID паттернов команды.</param>
    /// <param name="toneId">ID тона.</param>
    /// <param name="moodId">ID настроения.</param>
    /// <param name="visualColorId">Код зрительного канала.</param>
    /// <param name="checkUnicum">Проверять уникальность.</param>
    /// <param name="params">Параметры моторного действия (sessionId, token_sequence, fingerprint).</param>
    /// <returns>ID образа и сам образ.</returns>
    private (int Id, ActionsImage Image) CreateRecipeImageCore(
        int kind,
        List<int> actIdList,
        List<int> phraseIdList,
        List<int> commandPatternIdList,
        int toneId,
        int moodId,
        int visualColorId,
        bool checkUnicum,
        Dictionary<string, string> @params)
    {
      if (!AgentVisualColor.IsValidCode(visualColorId))
        visualColorId = AgentVisualColor.White;

      _lock.EnterUpgradeableReadLock();
      try
      {
        if (checkUnicum)
        {
          var existing = CheckUnicumActionsImageNoLock(kind, actIdList, phraseIdList, commandPatternIdList, toneId, moodId, visualColorId, @params);
          if (existing.Image != null)
            return existing;
        }

        _lock.EnterWriteLock();
        try
        {
          return CreateActionsImageCore(0, kind, actIdList, phraseIdList, commandPatternIdList, toneId, moodId, visualColorId, false, @params, allowEmptyLists: true);
        }
        finally
        {
          _lock.ExitWriteLock();
        }
      }
      finally
      {
        _lock.ExitUpgradeableReadLock();
      }
    }

    /// <summary>
    /// Создать образ действий с заданным ID без блокировки (внутренний вызов).
    /// </summary>
    /// <param name="id">ID образа; 0 — назначить при записи в хранилище по правилам ядра.</param>
    /// <param name="kind">Тип: 0 — объективное действие, 1 — субъективное предположение.</param>
    /// <param name="actIdList">Список ID действий.</param>
    /// <param name="phraseIdList">Список ID фраз.</param>
    /// <param name="toneId">ID тона.</param>
    /// <param name="moodId">ID настроения.</param>
    /// <param name="checkUnicum">Проверять уникальность.</param>
    /// <param name="visualColorId">Код зрительного канала (<see cref="AgentVisualColor"/>)</param>
    /// <param name="commandPatternIdList">Список ID паттернов команды</param>
    internal (int Id, ActionsImage Image) CreateNewActionsImageWithIdNoLock(
        int id,
        int kind,
        List<int> actIdList,
        List<int> phraseIdList,
        int toneId,
        int moodId,
        bool checkUnicum,
        int visualColorId = 0,
        List<int> commandPatternIdList = null)
    {
      return CreateActionsImageCore(id, kind, actIdList, phraseIdList, commandPatternIdList, toneId, moodId, visualColorId, checkUnicum);
    }

    /// <summary>
    /// Проверить уникальность образа действий (O(1) по индексу, иначе перебор).
    /// </summary>
    private (int Id, ActionsImage Image) CheckUnicumActionsImageNoLock(
        int kind,
        List<int> actIdList,
        List<int> phraseIdList,
        List<int> commandPatternIdList,
        int toneId,
        int moodId,
        int visualColorId,
        Dictionary<string, string> @params = null)
    {
      if (!AgentVisualColor.IsValidCode(visualColorId))
        visualColorId = AgentVisualColor.White;

      string key = ActionsImageUnicumKey(kind, actIdList, phraseIdList, commandPatternIdList, toneId, moodId, visualColorId, @params);
      if (_unicumActionsImageKeyToId.TryGetValue(key, out int existingId) &&
          _actionsImages.TryGetValue(existingId, out var existingImg))
        return (existingId, existingImg);

      foreach (var kvp in _actionsImages)
      {
        var v = kvp.Value;
        if (v == null)
          continue;

        if (kind != v.Kind)
          continue;

        if (!AddUtils.AreListsEqual(actIdList, v.ActIdList))
          continue;

        if (!AddUtils.AreListsEqual(phraseIdList, v.PhraseIdList))
          continue;

        if (!AddUtils.AreListsEqual(commandPatternIdList, v.CommandPatternIdList))
          continue;

        if (toneId != v.ToneId || moodId != v.MoodId)
          continue;

        if (v.VisualColorId != visualColorId)
          continue;

        // Сравниваем параметры (если оба не пустые и не совпадают — не дубликат)
        if (@params != null && @params.Count > 0)
        {
          if (v.Params == null || v.Params.Count == 0 || !AddUtils.DictEquals(@params, v.Params))
            continue; // параметры не совпали — это новый образ
        }

        _unicumActionsImageKeyToId[key] = kvp.Key;
        return (kvp.Key, v);
      }

      return (0, null);
    }

    /// <summary>
    /// Очищает все образы действий
    /// </summary>
    public void ClearAllActionsImages()
    {
      _lock.EnterWriteLock();
      try
      {
        _actionsImages.Clear();
        _unicumActionsImageKeyToId.Clear();
        _lastActionsImageId = 0;
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    /// <summary>
    /// Сохраняет все образы действий (action_images.dat) на диск.
    /// </summary>
    public (bool Success, string ErrorMessage) SaveAllActionsImages()
    {
      _lock.EnterWriteLock();
      try
      {
        return SaveActionsImagesNoLock();
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    #endregion

    #region Работа с файлами

    /// <summary>
    /// Создает каталог данных, если его нет
    /// </summary>
    private void EnsureDataDirectory()
    {
      if (!Directory.Exists(_psychicDataPath))
        Directory.CreateDirectory(_psychicDataPath);
    }

    private string GetActionsImagesFilePath()
    {
      return Path.Combine(_psychicDataPath, $"{ActionsImagesFileName}.dat");
    }

    /// <summary>
    /// Загружает образы действий из файла
    /// </summary>
    private void LoadActionsImages()
    {
      string filePath = GetActionsImagesFilePath();

      // Если файл не существует или невалиден, создаем новый с шапкой
      if (!File.Exists(filePath) || !FileValidator.IsValidActionsImagesFile(filePath))
      {
        try
        {
          EnsureDataDirectory();
          var lines = new List<string>
          {
            FileValidator.FileHeaders.ActionsImagesFormat,
            FileValidator.FileHeaders.ActionsImagesActIdList,
            FileValidator.FileHeaders.ActionsImagesPhraseIdList,
            FileValidator.FileHeaders.ActionsImagesToneId,
            FileValidator.FileHeaders.ActionsImagesMoodId,
            FileValidator.FileHeaders.ActionsImagesKind,
            FileValidator.FileHeaders.ActionsImagesVisualColorId,
            FileValidator.FileHeaders.ActionsImagesCommandPatternIdList,
            FileValidator.FileHeaders.ActionsImagesParams,
            FileValidator.FileHeaders.ActionsImagesCadPhraseId
          };

          File.WriteAllLines(filePath, lines);
          _actionsImages.Clear();
          _unicumActionsImageKeyToId.Clear();
          _lastActionsImageId = 0;
          return;
        }
        catch (Exception ex)
        {
          Logger.Error(ex.Message);
          throw;
        }
      }

      try
      {
        _lock.EnterWriteLock();
        try
        {
          _actionsImages.Clear();
          _unicumActionsImageKeyToId.Clear();
          _lastActionsImageId = 0;

          foreach (var line in File.ReadLines(filePath))
          {
            var trimmedLine = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmedLine) || trimmedLine.StartsWith("#"))
              continue;

            var parts = trimmedLine.Split('|');
            if (parts.Length < 6)
              continue;

            if (!int.TryParse(parts[0], out int id))
              continue;

            var actIdList = AddUtils.ParseIntList(parts[1]);
            var phraseIdList = AddUtils.ParseIntList(parts[2]);

            int toneId = 0;
            if (!string.IsNullOrWhiteSpace(parts[3]))
              int.TryParse(parts[3], out toneId);

            int moodId = 0;
            if (!string.IsNullOrWhiteSpace(parts[4]))
              int.TryParse(parts[4], out moodId);

            int kind = 0;
            if (!string.IsNullOrWhiteSpace(parts[5]))
              int.TryParse(parts[5], out kind);

            int visualColorId = AgentVisualColor.White;
            if (parts.Length > 6 && int.TryParse(parts[6].Trim(), out int parsedVisual))
              visualColorId = AgentVisualColor.IsValidCode(parsedVisual) ? parsedVisual : AgentVisualColor.White;

            var commandPatternIdList = parts.Length > 7 ? AddUtils.ParseIntList(parts[7]) : new List<int>();

            // 9-е поле (Params) опционально в старых файлах (как пусто)
            var @params = parts.Length > 8 ? AddUtils.ParseParams(parts[8]) : null;

            // 10-е поле (CadPhraseId) опционально в старых файлах (как 0)
            int cadPhraseId = 0;
            if (parts.Length > 9 && int.TryParse(parts[9].Trim(), out int parsedCad))
              cadPhraseId = parsedCad;

            // При загрузке из файла НЕ проверяем уникальность и НЕ фильтруем «пустые» наборы —
            // должны восстановить все записи как есть. Образ рецепта CAD-сессии/звена намеренно
            // не имеет ни моторных действий, ни фраз, ни командных паттернов (всё живёт в Params),
            // поэтому фильтр пустых наборов молча выбрасывал бы его при загрузке: автоматизм,
            // сохранённый ссылкой на такой образ, оставался бы с висячей ссылкой (ActionsImageID → null).
            CreateActionsImageCore(id, kind, actIdList, phraseIdList, commandPatternIdList, toneId, moodId, visualColorId, false, @params, allowEmptyLists: true, cadPhraseId);
          }
        }
        finally
        {
          _lock.ExitWriteLock();
        }
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
      }
    }

    /// <summary>
    /// Сохраняет образы действий в файл
    /// </summary>
    internal (bool Success, string ErrorMessage) SaveActionsImages()
    {
      _lock.EnterReadLock();
      try
      {
        return SaveActionsImagesNoLock();
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Сохраняет образы действий в файл (без блокировки - для внутреннего использования)
    /// </summary>
    private (bool Success, string ErrorMessage) SaveActionsImagesNoLock()
    {
      try
      {
        var lines = new List<string>
        {
          FileValidator.FileHeaders.ActionsImagesFormat,
          FileValidator.FileHeaders.ActionsImagesActIdList,
          FileValidator.FileHeaders.ActionsImagesPhraseIdList,
          FileValidator.FileHeaders.ActionsImagesToneId,
          FileValidator.FileHeaders.ActionsImagesMoodId,
          FileValidator.FileHeaders.ActionsImagesKind,
          FileValidator.FileHeaders.ActionsImagesVisualColorId,
          FileValidator.FileHeaders.ActionsImagesCommandPatternIdList,
          FileValidator.FileHeaders.ActionsImagesParams,
          FileValidator.FileHeaders.ActionsImagesCadPhraseId
        };

        foreach (var kvp in _actionsImages.OrderBy(x => x.Key))
        {
          var v = kvp.Value;
          if (v == null)
            continue;

          var line = $"{v.Id}|";

          line += AddUtils.IntListToString(v.ActIdList) + "|";
          line += AddUtils.IntListToString(v.PhraseIdList) + "|";
          line += $"{v.ToneId}|";
          line += $"{v.MoodId}|";
          line += $"{v.Kind}|";
          line += $"{v.VisualColorId}|";
          line += AddUtils.IntListToString(v.CommandPatternIdList) + "|";
          line += AddUtils.ParamsToString(v.Params) + "|";
          line += $"{v.CadPhraseId}";

          lines.Add(line);
        }

        var minLinesCount = lines.Count == 10 ? 10 : 11;
        var result = FileValidator.SafeSaveFile(
            GetActionsImagesFilePath(),
            lines,
            content => FileValidator.IsValidActionsImagesFile(string.Join(Environment.NewLine, content)),
            minLinesCount: minLinesCount,
            fileDescription: "образов действий");

        return result;
      }
      catch (Exception ex)
      {
        return (false, ex.Message);
      }
    }

    #endregion

    #region Вспомогательные методы

    /// <summary>
    /// Проверяет, является ли ID цепочкой действий
    /// </summary>
    /// <param name="actionId">ID действия</param>
    /// <returns>True, если это цепочка действий</returns>
    public bool IsActionChain(int actionId)
    {
      return actionId >= PrefixActionIdValue;
    }

    /// <summary>
    /// Получает ID цепочки из общего ID действия
    /// </summary>
    /// <param name="actionId">ID действия (может быть одиночным или цепочкой)</param>
    /// <returns>ID цепочки или 0, если не цепочка</returns>
    public int GetChainIdFromActionId(int actionId)
    {
      return IsActionChain(actionId) ? actionId - PrefixActionIdValue : 0;
    }

    /// <summary>
    /// Создает ID для цепочки действий
    /// </summary>
    /// <param name="chainId">ID цепочки</param>
    /// <returns>ID действия для цепочки</returns>
    public int CreateActionIdForChain(int chainId)
    {
      return chainId + PrefixActionIdValue;
    }

    #endregion

    #region IDisposable

    /// <summary>
    /// Освобождает ресурсы, используемые объектом ActionsImagesSystem
    /// </summary>
    public void Dispose()
    {
      if (_disposed) return;
      try
      {
        SaveActionsImages();
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
      }
      finally
      {
        _lock?.Dispose();
        _disposed = true;
        _instance = null;
      }
    }

    #endregion
  }
}