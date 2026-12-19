using ISIDA.Common;
using ISIDA.Gomeostas;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ISIDA.Reflexes
{
  /// <summary>
  /// Дискретные коды зрительного канала симбионта (фон сцены / поле зрения).
  /// 0 — белый по умолчанию; 1 — чёрный; 2–8 — семь спектральных оттенков (для протоколов компаундного CS).
  /// </summary>
  public static class AgentVisualColor
  {
    /// <summary>Код белого фона (по умолчанию)</summary>
    public const int White = 0;
    /// <summary>Код чёрного фона.</summary>
    public const int Black = 1;
    /// <summary>Минимальный допустимый код.</summary>
    public const int MinCode = 0;
    /// <summary>Максимальный допустимый код (семь спектральных оттенков после чёрного).</summary>
    public const int MaxCode = 8;

    /// <summary>Проверка, что код входит в диапазон зрительного канала.</summary>
    public static bool IsValidCode(int code) => code >= MinCode && code <= MaxCode;

    /// <summary>Краткое имя цвета для UI.</summary>
    public static string GetDisplayName(int code)
    {
      switch (code)
      {
        case 0: return "Белый";
        case 1: return "Чёрный";
        case 2: return "Красный";
        case 3: return "Оранжевый";
        case 4: return "Жёлтый";
        case 5: return "Зелёный";
        case 6: return "Голубой";
        case 7: return "Синий";
        case 8: return "Фиолетовый";
        default: return $"Код {code}";
      }
    }
  }

  /// <summary>
  /// Образы восприятия рефлексов
  /// </summary>
  public sealed class PerceptionImagesSystem : IDisposable
  {
    private readonly ReaderWriterLockSlim _lock = new ReaderWriterLockSlim();
    private bool _disposed = false;
    private readonly GeneticReflexesSystem _geneticReflexesSystem;
    private readonly GomeostasSystem _gomeostas;

    #region Инициализация

    private static PerceptionImagesSystem _instance;

    /// <summary>
    /// Глобальный экземпляр системы образов восприятия. Должен быть инициализирован через InitializeInstance()
    /// </summary>
    public static PerceptionImagesSystem Instance => _instance ??
        throw new InvalidOperationException("PerceptionImagesSystem не инициализирован. Вызовите InitializeInstance().");

    /// <summary>
    /// Флаг инициализации класса
    /// </summary>
    public static bool IsInitialized => _instance != null;

    /// <summary>
    /// Инициализирует глобальный экземпляр системы образов восприятия
    /// </summary>
    /// <param name="gomeostasSystem">Система параметров гомеостаза</param>
    /// <param name="geneticReflexesSystem">Система генетических рефлексов</param>
    /// <exception cref="InvalidOperationException">Выбрасывается, если система уже была инициализирована ранее</exception>
    public static void InitializeInstance(GomeostasSystem gomeostasSystem, GeneticReflexesSystem geneticReflexesSystem)
    {
      if (_instance != null)
        throw new InvalidOperationException("PerceptionImagesSystem уже инициализирован.");

      _instance = new PerceptionImagesSystem(gomeostasSystem, geneticReflexesSystem);
    }

    private PerceptionImagesSystem(GomeostasSystem gomeostasSystem, GeneticReflexesSystem geneticReflexesSystem)
    {
      _geneticReflexesSystem = geneticReflexesSystem ?? throw new ArgumentNullException(nameof(geneticReflexesSystem));
      _gomeostas = gomeostasSystem ?? throw new ArgumentNullException(nameof(gomeostasSystem));

      try
      {
        EnsureDataDirectory();
        LoadPerceptionImages();
        LoadBehaviorStyleImages();
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
        throw;
      }
    }

    #endregion

    #region Константы и структуры

    private const string PerceptionImagesFileName = "PerceptionImages";
    private const string BehaviorStyleImagesFileName = "BehaviorStyleImages";

    /// <summary>
    /// Коды каналов образа восприятия (<see cref="PerceptionImage.ChannelId"/>, ТЗ CadOps R6):
    /// 0 — Legacy/смешанный (все существующие образы), 1 — вербальный, 2 — CadOps (CAD-операции).
    /// CAD-образы одноканальны: <c>PhraseIdList</c> хранит узел дерева <c>CadOpPhrases</c>,
    /// канал различает <c>ChannelId</c> (коллизия ID между каналами снята).
    /// </summary>
    public static class PerceptionChannel
    {
      /// <summary>Legacy/смешанный канал (значение по умолчанию; старые образы).</summary>
      public const int Legacy = 0;

      /// <summary>Вербальный канал (фразы вербального стимула).</summary>
      public const int Verbal = 1;

      /// <summary>Канал CAD-операций (узлы дерева CadOpPhrases).</summary>
      public const int CadOps = 2;
    }

    /// <summary>
    /// Образы восприятия рефлексов
    /// </summary>
    public class PerceptionImage
    {
      /// <summary>
      /// Уникальный идентификатор образа
      /// </summary>
      public int Id { get; set; }

      /// <summary>
      /// Список ID воздействий с пульта
      /// </summary>
      public List<int> InfluenceActionsList { get; set; } = new List<int>();

      /// <summary>
      /// Список ID фраз
      /// </summary>
      public List<int> PhraseIdList { get; set; } = new List<int>();

      /// <summary>
      /// Список ID паттернов команды (CommandChannel PhraseTree)
      /// </summary>
      public List<int> CommandPatternIdList { get; set; } = new List<int>();

      /// <summary>
      /// Код канала образа (<see cref="PerceptionChannel"/>, ТЗ CadOps R6): 0 — Legacy/смешанный,
      /// 1 — вербальный, 2 — CadOps.
      /// </summary>
      public int ChannelId { get; set; }

      /// <summary>
      /// ID узла CadOp-фразы (<c>CadOpPhrases</c>) — отдельное поле CAD-канала (PLAN-4 D21).
      /// <see cref="PhraseIdList"/> остаётся чисто вербальным: ID вербального и CAD-деревьев —
      /// разные пространства, класть CAD-узел в <see cref="PhraseIdList"/> нельзя (тултипы и
      /// резолв имён читают его через вербальный канал). 0 — CAD-фраза не задана.
      /// </summary>
      public int CadPhraseId { get; set; }

      /// <summary>
      /// Код зрительного канала (см. <see cref="AgentVisualColor"/>). Всегда задан; по умолчанию белый (0).
      /// </summary>
      public int VisualColorId { get; set; }
    }

    /// <summary>
    /// Степень специфичности пускового образа по числу задействованных модальностей:
    /// 3 — действия и фраза; 2 — только действия или только фраза (плюс учёт цвета в совпадении);
    /// 1 — ни действий, ни фраз (только цвет как опора; редко).
    /// </summary>
    public static int GetTriggerSpecificityTier(PerceptionImage img)
    {
      if (img == null) return 0;
      bool hasA = img.InfluenceActionsList?.Any() == true;
      bool hasP = img.PhraseIdList?.Any() == true;
      if (hasA && hasP) return 3;
      if (hasA || hasP) return 2;
      return 1;
    }

    /// <summary>
    /// Число модальностей, задающих «компаунд» (для суммации нескольких CS): действие, речь,
    /// команда (CommandChannel PhraseTree), ненулевой цвет.
    /// </summary>
    public static int CompoundModalityCount(PerceptionImage img)
    {
      if (img == null) return 0;
      int n = 0;
      if (img.InfluenceActionsList?.Any() == true) n++;
      if (img.PhraseIdList?.Any() == true) n++;
      if (img.CommandPatternIdList?.Any() == true) n++;
      if (img.VisualColorId != AgentVisualColor.White) n++;
      return n;
    }

    /// <summary>
    /// Множество list1 содержится в list2 (с учётом кратности через группировку минимальных Count).
    /// Пустой list1 не ограничивает.
    /// </summary>
    public static bool IsIntListSubset(List<int> small, List<int> large)
    {
      if (small == null || !small.Any()) return true;
      if (large == null) return false;
      var gSmall = small.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
      var gLarge = large.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
      foreach (var kv in gSmall)
      {
        if (!gLarge.TryGetValue(kv.Key, out int c) || c < kv.Value)
          return false;
      }
      return true;
    }

    /// <summary>
    /// Два пусковых образа совместимы для активации одного у-рефлекса по иерархии «часть — целое»:
    /// либо I ⊆ S (богаче стимул, беднее запись рефлекса), либо S ⊆ I (богаче запись, беднее стимул).
    /// Цвет участвует в проверке подмножества как модальность: White (отсутствие цвета)
    /// допускает любое значение у партнёра, а два различных ненулевых цвета конфликтуют.
    /// Командный канал (CommandPatternIdList) участвует как отдельная модальность подмножества.
    /// Дополнительно: кросс-канальная совместимость для сенсорной прекондиции — если у стимула
    /// команда, а у триггера фраза (и наоборот), образы считаются совместимыми, поскольку
    /// разные модальности не конфликтуют (позволяют активацию через сенсорную связь CS₁→CS₂).
    /// </summary>
    public static bool StimulusImagesHierarchyCompatible(PerceptionImage stimulus, PerceptionImage reflexTrigger)
    {
      if (stimulus == null || reflexTrigger == null) return false;

      int sColor = stimulus.VisualColorId;
      int tColor = reflexTrigger.VisualColorId;

      bool colorTriggerSubsetStimulus = tColor == AgentVisualColor.White || tColor == sColor;
      bool colorStimulusSubsetTrigger = sColor == AgentVisualColor.White || sColor == tColor;

      // iSubsetS: триггер ⊆ стимул (богаче стимул)
      bool iSubsetS = colorTriggerSubsetStimulus &&
          IsIntListSubset(reflexTrigger.InfluenceActionsList, stimulus.InfluenceActionsList) &&
          IsIntListSubset(reflexTrigger.PhraseIdList, stimulus.PhraseIdList) &&
          IsIntListSubset(reflexTrigger.CommandPatternIdList, stimulus.CommandPatternIdList);

      // sSubsetI: стимул ⊆ триггер (богаче триггер)
      bool sSubsetI = colorStimulusSubsetTrigger &&
          IsIntListSubset(stimulus.InfluenceActionsList, reflexTrigger.InfluenceActionsList) &&
          IsIntListSubset(stimulus.PhraseIdList, reflexTrigger.PhraseIdList) &&
          IsIntListSubset(stimulus.CommandPatternIdList, reflexTrigger.CommandPatternIdList);

      // Кросс-канальная совместимость для сенсорной прекондиции:
      // разные модальности (команда vs фраза) не конфликтуют — позволяют активацию
      // через сенсорную связь CS₁→CS₂, даже если строгое подмножество не выполняется.
      bool crossChannel =
          (stimulus.CommandPatternIdList?.Any() == true &&
           reflexTrigger.PhraseIdList?.Any() == true &&
           (stimulus.PhraseIdList == null || !stimulus.PhraseIdList.Any()) &&
           (reflexTrigger.CommandPatternIdList == null || !reflexTrigger.CommandPatternIdList.Any())) ||
          (stimulus.PhraseIdList?.Any() == true &&
           reflexTrigger.CommandPatternIdList?.Any() == true &&
           (stimulus.CommandPatternIdList == null || !stimulus.CommandPatternIdList.Any()) &&
           (reflexTrigger.PhraseIdList == null || !reflexTrigger.PhraseIdList.Any()));

      return iSubsetS || sSubsetI || crossChannel;
    }

    /// <summary>
    /// Строгое равенство содержимого образов (включая цвет, канал, CAD-фразу и списки модальностей).
    /// </summary>
    public static bool PerceptionImagesEqual(PerceptionImage a, PerceptionImage b)
    {
      if (a == null || b == null) return false;
      return a.VisualColorId == b.VisualColorId &&
             a.ChannelId == b.ChannelId &&
             a.CadPhraseId == b.CadPhraseId &&
             a.InfluenceActionsList.OrderBy(x => x).SequenceEqual(b.InfluenceActionsList.OrderBy(x => x)) &&
             a.PhraseIdList.OrderBy(x => x).SequenceEqual(b.PhraseIdList.OrderBy(x => x)) &&
             a.CommandPatternIdList.OrderBy(x => x).SequenceEqual(b.CommandPatternIdList.OrderBy(x => x));
    }

    /// <summary>
    /// Образы контекстов реагиварония
    /// </summary>
    public class BehaviorStyleImage
    {
      /// <summary>
      /// Уникальный идентификатор образа
      /// </summary>
      public int Id { get; set; }

      /// <summary>
      /// Список ID стилей реагирования
      /// </summary>
      public List<int> BehaviorStylesList { get; set; } = new List<int>();
    }

    #endregion

    #region Поля и свойства

    private readonly Dictionary<int, PerceptionImage> _perceptionImages = new Dictionary<int, PerceptionImage>();
    private readonly Dictionary<int, BehaviorStyleImage> _behaviorStyleImages = new Dictionary<int, BehaviorStyleImage>();
    private int _lastBehaviorStyleImageId = 0;
    private int _lastPerceptionImageId = 0;

    #endregion

    #region Управление образами

    /// <summary>
    /// Возвращает список всех образов восприятия рефлексов
    /// </summary>
    /// <returns>Копия списка образов восприятия рефлексов</returns>
    public List<PerceptionImage> GetAllPerceptionImagesList()
    {
      _lock.EnterReadLock();
      try
      {
        return _perceptionImages.Values.ToList();
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Возвращает образ восприятия по его ID (или <c>null</c>, если образа нет).
    /// </summary>
    /// <param name="imageId">ID образа восприятия.</param>
    /// <returns>Образ восприятия либо <c>null</c>.</returns>
    public PerceptionImage GetPerceptionImageById(int imageId)
    {
      if (imageId <= 0)
        return null;

      _lock.EnterReadLock();
      try
      {
        return _perceptionImages.TryGetValue(imageId, out var image) ? image : null;
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Возвращает список всех образов стилей реагирования
    /// </summary>
    /// <returns>Копия списка образов стилей реагирования</returns>
    public List<BehaviorStyleImage> GetAllBehaviorStyleImagesList()
    {
      _lock.EnterReadLock();
      try
      {
        return _behaviorStyleImages.Values.ToList();
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Добавляет новый образ стилей реагирования или возвращает ID существующего
    /// </summary>
    /// <param name="behaviorStylesList">Список ID стилей реагирования</param>
    /// <returns>ID существующего или нового образа. 0 если ошибка</returns>
    public int AddBehaviorStyleImage(List<int> behaviorStylesList)
    {
      // образы нужны уже на стадии 0 - для привязки к дереву рефлексов
      if (behaviorStylesList == null || !behaviorStylesList.Any())
        return 0;

      var newBehaviorStyleImage = new BehaviorStyleImage
      {
        BehaviorStylesList = behaviorStylesList.OrderBy(x => x).ToList()
      };

      int resultId = 0;

      _lock.EnterWriteLock();
      try
      {
        var existingImage = _behaviorStyleImages.Values.FirstOrDefault(existing =>
            IsAreBehaviorStyleImage(existing, newBehaviorStyleImage));

        if (existingImage != null)
          resultId = existingImage.Id;
        else
        {
          int newId = ++_lastBehaviorStyleImageId;
          var styleImage = new BehaviorStyleImage
          {
            Id = newId,
            BehaviorStylesList = behaviorStylesList.OrderBy(x => x).ToList()
          };

          _behaviorStyleImages.Add(newId, styleImage);
          resultId = newId;
        }
      }
      finally
      {
        _lock.ExitWriteLock();
      }

      return resultId;
    }

    private bool IsAreBehaviorStyleImage(BehaviorStyleImage existing, BehaviorStyleImage newImage)
    {
      if (existing == null || newImage == null) return false;

      return existing.BehaviorStylesList.OrderBy(x => x).SequenceEqual(
             newImage.BehaviorStylesList.OrderBy(x => x));
    }

    /// <summary>
    /// Добавляет новый образ восприятия рефлексов или возвращает ID существующего
    /// </summary>
    /// <param name="influenceActionList">Список ID воздействий с пульта</param>
    /// <param name="phraseIdList">Список ID фраз</param>
    /// <param name="visualColorId">Код зрительного канала (<see cref="AgentVisualColor"/>)</param>
    /// <param name="commandPatternIdList">Список ID паттернов команды</param>
    /// <param name="channelId">Код канала образа (<see cref="PerceptionChannel"/>): 0 — Legacy, 1 — вербальный, 2 — CadOps (ТЗ CadOps R6). CAD-образы одноканальны.</param>
    /// <param name="cadPhraseId">ID узла CAD-фразы (<c>CadOpPhrases</c>, PLAN-4 D21); 0 — не задан. Для CAD-каналов фраза передаётся только здесь, не в <paramref name="phraseIdList"/>.</param>
    /// <returns>ID существующего или нового образа. 0 если ошибка</returns>
    public int AddPerceptionImage(List<int> influenceActionList, List<int> phraseIdList, int visualColorId = 0, List<int> commandPatternIdList = null, int channelId = PerceptionChannel.Legacy, int cadPhraseId = 0)
    {
      if (!AgentVisualColor.IsValidCode(visualColorId))
        visualColorId = AgentVisualColor.White;

      bool hasA = influenceActionList != null && influenceActionList.Any();
      bool hasP = phraseIdList != null && phraseIdList.Any();
      bool hasCommand = commandPatternIdList != null && commandPatternIdList.Any();
      bool hasColorSignal = visualColorId != AgentVisualColor.White;
      if (!hasA && !hasP && !hasCommand && !hasColorSignal && cadPhraseId <= 0)
        return 0;

      var newPerceptionImage = new PerceptionImage
      {
        InfluenceActionsList = influenceActionList?.OrderBy(x => x).ToList() ?? new List<int>(),
        PhraseIdList = phraseIdList?.OrderBy(x => x).ToList() ?? new List<int>(),
        // Порядок командного канала нормализуем сортировкой — иначе [3,1] и [1,3] дают
        // разные образы и дедупликация ниже не срабатывает (дубликат с новым ID).
        CommandPatternIdList = commandPatternIdList?.OrderBy(x => x).ToList() ?? new List<int>(),
        ChannelId = channelId,
        CadPhraseId = cadPhraseId,
        VisualColorId = visualColorId
      };

      int resultId = 0;

      _lock.EnterWriteLock();
      try
      {
        var existingImage = _perceptionImages.Values.FirstOrDefault(existing =>
            IsArePerceptionImage(existing, newPerceptionImage));

        if (existingImage != null)
          resultId = existingImage.Id;
        else
        {
          int newId = ++_lastPerceptionImageId;
          var perceptionImage = new PerceptionImage
          {
            Id = newId,
            InfluenceActionsList = newPerceptionImage.InfluenceActionsList,
            PhraseIdList = newPerceptionImage.PhraseIdList,
            CommandPatternIdList = newPerceptionImage.CommandPatternIdList,
            ChannelId = newPerceptionImage.ChannelId,
            CadPhraseId = newPerceptionImage.CadPhraseId,
            VisualColorId = visualColorId
          };

          _perceptionImages.Add(newId, perceptionImage);
          resultId = newId;
        }
      }
      finally
      {
        _lock.ExitWriteLock();
      }

      return resultId;
    }

    private bool IsArePerceptionImage(PerceptionImage existing, PerceptionImage newImage)
    {
      if (existing == null || newImage == null) return false;

      return existing.VisualColorId == newImage.VisualColorId &&
             existing.ChannelId == newImage.ChannelId &&
             // PLAN-4 D21: дедуп CAD-образов по ChannelId + CadPhraseId (O(1), без сравнения словарей).
             existing.CadPhraseId == newImage.CadPhraseId &&
             existing.InfluenceActionsList.OrderBy(x => x).SequenceEqual(
                 newImage.InfluenceActionsList.OrderBy(x => x)) &&
             existing.PhraseIdList.OrderBy(x => x).SequenceEqual(
                 newImage.PhraseIdList.OrderBy(x => x)) &&
             existing.CommandPatternIdList.OrderBy(x => x).SequenceEqual(
                 newImage.CommandPatternIdList.OrderBy(x => x));
    }

    /// <summary>
    /// Каскадно удаляет указанный actionId из InfluenceActionsList всех образов восприятия.
    /// Вызывается при удалении триггера воздействия для освобождения связи.
    /// </summary>
    /// <param name="actionId">ID удаляемого воздействия с пульта.</param>
    /// <returns>Число изменённых образов.</returns>
    public int RemoveInfluenceActionFromAllImages(int actionId)
    {
      if (actionId <= 0) return 0;

      _lock.EnterWriteLock();
      try
      {
        int changed = 0;
        foreach (var image in _perceptionImages.Values)
        {
          if (image.InfluenceActionsList != null && image.InfluenceActionsList.Remove(actionId))
          {
            changed++;
          }
        }
        return changed;
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    /// <summary>
    /// Очищает все образы восприятия
    /// </summary>
    public void ClearAllPerceptionImages()
    {
      _lock.EnterWriteLock();
      try
      {
        _perceptionImages.Clear();
        _lastPerceptionImageId = 0;
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    /// <summary>
    /// Очищает все образы стилей поведения
    /// </summary>
    public void ClearAllBehaviorStyleImages()
    {
      _lock.EnterWriteLock();
      try
      {
        _behaviorStyleImages.Clear();
        _lastBehaviorStyleImageId = 0;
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
      string directory = Path.GetDirectoryName(GetPerceptionImagesFilePath());
      if (!Directory.Exists(directory))
      {
        Directory.CreateDirectory(directory);
      }
    }

    private string GetPerceptionImagesFilePath()
    {
      string reflexesPath = _geneticReflexesSystem.GetGeneticReflexesFilePath();
      string directory = Path.GetDirectoryName(reflexesPath);
      return Path.Combine(directory, $"{PerceptionImagesFileName}.dat");
    }

    private string GetBehaviorStyleImagesFilePath()
    {
      string reflexesPath = _geneticReflexesSystem.GetGeneticReflexesFilePath();
      string directory = Path.GetDirectoryName(reflexesPath);
      return Path.Combine(directory, $"{BehaviorStyleImagesFileName}.dat");
    }

    /// <summary>
    /// Проверяет валидность файла образов стилей поведения
    /// </summary>
    private bool IsValidBehaviorStyleImagesFile(string filePath)
    {
      if (!File.Exists(filePath))
        return false;

      try
      {
        var lines = File.ReadLines(filePath).ToList();
        return IsValidBehaviorStyleImagesFile(lines);
      }
      catch
      {
        return false;
      }
    }

    /// <summary>
    /// Проверяет валидность содержимого файла образов стилей поведения
    /// </summary>
    private bool IsValidBehaviorStyleImagesFile(IEnumerable<string> lines)
    {
      if (lines == null)
        return false;

      var lineList = lines.ToList();
      if (lineList.Count < 1)
        return false;

      foreach (var line in lineList)
      {
        var trimmed = line?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith("#", StringComparison.Ordinal))
          continue;

        var parts = trimmed.Split('|');
        if (parts.Length < 2)
          return false;

        if (!int.TryParse(parts[0], out _))
          return false;

        return true;
      }

      return true; // только шапка — допустимо
    }

    /// <summary>
    /// Загружает образы восприятия из файла
    /// </summary>
    private void LoadPerceptionImages()
    {
      string filePath = GetPerceptionImagesFilePath();

      if (!FileValidator.IsValidPerceptionImagesFile(filePath))
        return;

      try
      {
        _lock.EnterWriteLock();
        try
        {
          _perceptionImages.Clear();
          _lastPerceptionImageId = 0;

          foreach (var line in File.ReadLines(filePath))
          {
            var trimmedLine = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmedLine) || trimmedLine.StartsWith("#"))
              continue;

            var parts = trimmedLine.Split('|');
            if (parts.Length < 3)
              continue;

            if (!int.TryParse(parts[0], out int id))
              continue;

            int colorId = AgentVisualColor.White;
            var commandPatternIdList = new List<int>();
            int channelId = PerceptionChannel.Legacy;
            int cadPhraseId = 0;
            if (parts.Length == 4)
            {
              if (int.TryParse(parts[3].Trim(), out int parsedColorOld))
                colorId = AgentVisualColor.IsValidCode(parsedColorOld) ? parsedColorOld : AgentVisualColor.White;
            }
            else if (parts.Length >= 5)
            {
              commandPatternIdList = AddUtils.ParseIntList(parts[3]).OrderBy(x => x).ToList();
              if (int.TryParse(parts[4].Trim(), out int parsedColor))
                colorId = AgentVisualColor.IsValidCode(parsedColor) ? parsedColor : AgentVisualColor.White;
              // Шестое поле ChannelId (ТЗ CadOps R6) — опционально; в старых файлах отсутствует (Legacy=0).
              if (parts.Length >= 6 && int.TryParse(parts[5].Trim(), out int parsedChannel))
                channelId = parsedChannel;
              // Седьмое поле CadPhraseId (PLAN-4 D21) — опционально; в старых файлах отсутствует (0).
              if (parts.Length >= 7 && int.TryParse(parts[6].Trim(), out int parsedCad))
                cadPhraseId = parsedCad;
            }

            var perceptionImage = new PerceptionImage
            {
              Id = id,
              InfluenceActionsList = AddUtils.ParseIntList(parts[1]),
              PhraseIdList = AddUtils.ParseIntList(parts[2]),
              CommandPatternIdList = commandPatternIdList,
              ChannelId = channelId,
              CadPhraseId = cadPhraseId,
              VisualColorId = colorId
            };

            _perceptionImages[id] = perceptionImage;
            if (id > _lastPerceptionImageId)
              _lastPerceptionImageId = id;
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
    /// Загружает образы стилей поведения из файла
    /// </summary>
    private void LoadBehaviorStyleImages()
    {
      string filePath = GetBehaviorStyleImagesFilePath();

      if (!IsValidBehaviorStyleImagesFile(filePath))
        return;

      try
      {
        _lock.EnterWriteLock();
        try
        {
          _behaviorStyleImages.Clear();
          _lastBehaviorStyleImageId = 0;

          foreach (var line in File.ReadLines(filePath))
          {
            var trimmedLine = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmedLine) || trimmedLine.StartsWith("#"))
              continue;

            var parts = trimmedLine.Split('|');
            if (parts.Length < 2)
              continue;

            if (!int.TryParse(parts[0], out int id))
              continue;

            var behaviorStyleImage = new BehaviorStyleImage
            {
              Id = id,
              BehaviorStylesList = AddUtils.ParseIntList(parts[1])
            };

            _behaviorStyleImages[id] = behaviorStyleImage;
            if (id > _lastBehaviorStyleImageId)
              _lastBehaviorStyleImageId = id;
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
    /// Сохраняет образы восприятия в файл
    /// </summary>
    internal (bool Success, string ErrorMessage) SavePerceptionImages()
    {
      try
      {
        var lines = new List<string>
                {
                  FileValidator.FileHeaders.PerceptionImagesFormat,
                  FileValidator.FileHeaders.PerceptionImagesLists,
                  FileValidator.FileHeaders.PerceptionImagesCommandPatternIdList,
                  FileValidator.FileHeaders.PerceptionImagesVisualColor,
                  FileValidator.FileHeaders.PerceptionImagesChannelId,
                  FileValidator.FileHeaders.PerceptionImagesCadPhraseId
                };

        foreach (var image in _perceptionImages.Values.OrderBy(x => x.Id))
        {
          lines.Add($"{image.Id}|{AddUtils.IntListToString(image.InfluenceActionsList)}|" +
                    $"{AddUtils.IntListToString(image.PhraseIdList)}|" +
                    $"{AddUtils.IntListToString(image.CommandPatternIdList)}|{image.VisualColorId}|" +
                    $"{image.ChannelId}|{image.CadPhraseId}");
        }

        var lineCount = 4;
        if (lines.Count == 2)
          lineCount = 2; // для случая очистки всего кроме шапки

        var result = FileValidator.SafeSaveFile(
            GetPerceptionImagesFilePath(),
            lines,
            FileValidator.IsValidPerceptionImagesFile,
            minLinesCount: lineCount,
            fileDescription: "образов восприятия");

        return result;
      }
      catch (Exception ex)
      {
        return (false, ex.Message);
      }
    }

    /// <summary>
    /// Сохраняет образы стилей поведения в файл
    /// </summary>
    internal (bool Success, string ErrorMessage) SaveBehaviorStyleImages()
    {
      try
      {
        var lines = new List<string>
                {
                  "# ID|BehaviorStylesList",
                  "# Формат списка: id1,id2,id3"
                };

        foreach (var image in _behaviorStyleImages.Values.OrderBy(x => x.Id))
        {
          lines.Add($"{image.Id}|{AddUtils.IntListToString(image.BehaviorStylesList)}");
        }

        var lineCount = 3;
        if (lines.Count == 2)
          lineCount = 2; // для случая очистки всего кроме шапки

        var result = FileValidator.SafeSaveFile(
            GetBehaviorStyleImagesFilePath(),
            lines,
            content => IsValidBehaviorStyleImagesFile(string.Join(Environment.NewLine, content)),
            minLinesCount: lineCount,
            fileDescription: "образов стилей поведения");

        return result;
      }
      catch (Exception ex)
      {
        return (false, ex.Message);
      }
    }

    /// <summary>
    /// Сохраняет все образы восприятия и стилей поведения на диск.
    /// </summary>
    public (bool Success, string ErrorMessage) SaveAllImages()
    {
      try
      {
        SaveAll();
        return (true, string.Empty);
      }
      catch (Exception ex)
      {
        return (false, ex.Message);
      }
    }

    /// <summary>
    /// Сохраняет все данные образов
    /// </summary>
    internal void SaveAll()
    {
      try
      {
        SavePerceptionImages();
        SaveBehaviorStyleImages();
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
      }
    }

    #endregion

    #region Очистка фраз

    /// <summary>
    /// Очищает все PhraseIdList в образах восприятия
    /// </summary>
    public void ClearAllPhraseIds()
    {
      _lock.EnterWriteLock();
      try
      {
        foreach (var image in _perceptionImages.Values)
        {
          image.PhraseIdList.Clear();
        }
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    #endregion

    #region Очистка паттернов команды

    /// <summary>
    /// Очищает все CommandPatternIdList в образах восприятия
    /// </summary>
    public void ClearAllCommandPatternIds()
    {
      _lock.EnterWriteLock();
      try
      {
        foreach (var image in _perceptionImages.Values)
        {
          image.CommandPatternIdList.Clear();
        }
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    #endregion

    #region Очистка по каналу

    /// <summary>
    /// Удаляет образы восприятия заданного канала (<see cref="PerceptionImage.ChannelId"/>,
    /// ТЗ CadOps R3 — channel-scoped cleanup). Вызывается при очистке соответствующего канала;
    /// образы других каналов не затрагиваются. Возвращает число удалённых образов.
    /// </summary>
    /// <param name="channelId">Код канала (<see cref="PerceptionChannel"/>).</param>
    /// <returns>Число удалённых образов.</returns>
    public int RemoveImagesByChannel(int channelId)
    {
      _lock.EnterWriteLock();
      try
      {
        var toRemove = _perceptionImages.Values
            .Where(img => img.ChannelId == channelId)
            .Select(img => img.Id)
            .ToList();

        foreach (int id in toRemove)
          _perceptionImages.Remove(id);

        return toRemove.Count;
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    #endregion

    #region IDisposable

    /// <summary>
    /// Освобождает ресурсы, используемые объектом PerceptionImagesSystem
    /// </summary>
    public void Dispose()
    {
      if (_disposed) return;
      try
      {
        SaveAll();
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