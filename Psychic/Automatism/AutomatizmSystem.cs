using ISIDA.Common;
using ISIDA.Reflexes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace ISIDA.Psychic.Automatism
{
  /// <summary>
  /// Автоматизм - может совершать внешние действия или внутренние произвольные действия.
  /// NextID — ID цепочки, запускаемой после выполнения этого автоматизма (0 — цепочка не привязана); по этому полю движок определяет, стартовать ли цепочку.
  /// </summary>
  public class Automatizm
  {
    /// <summary>
    /// ID автоматизма
    /// </summary>
    public int ID { get; set; }

    /// <summary>
    /// ID объекта, к которому привязан автоматизм
    /// (может быть привязан к узлу дерева, к фразе или действиям)
    /// </summary>
    public int BranchID { get; set; }

    /// <summary>
    /// (БЕС)ПОЛЕЗНОСТЬ: -10 вред 0 +10 +n польза
    /// </summary>
    public int Usefulness { get; set; }

    /// <summary>
    /// ID образа действий
    /// </summary>
    public int ActionsImageID { get; set; }

    /// <summary>ID цепочки автоматизмов, запускаемой после этого автоматизма (0 — нет).</summary>
    public int NextID { get; set; }

    /// <summary>
    /// Энергичность действия или фразы (от 1 до 10, по умолчанию = 5)
    /// </summary>
    public int Energy { get; set; } = 5;

    /// <summary>
    /// Уверенность: 0 — предположение, 1 — чужие сведения, 2 — проверенное собственное знание (штатный автоматизм на ветке).
    /// </summary>
    /// <remarks>
    /// ИНВАРИАНТ (обязателен для логики дерева и зеркала на ст.3): на один <see cref="BranchID"/> может приходиться
    /// не более одного автоматизма с Belief=2. При назначении штатного (2) снимается только <b>Belief=2</b> с прочих
    /// автоматизмов той же ветки (им выставляется 0); Belief 0 и 1 у соседей на ветке не меняются.
    /// Значение 2 задавать только через <see cref="AutomatizmSystem.SetAutomatizmBelief"/> — прямое присвоение свойству
    /// ломает инвариант и кэш <c>_automatizmBelief2FromTreeNodeId</c>.
    /// </remarks>
    public int Belief { get; set; }

    /// <summary>
    /// Надежность: число использований с подтверждением (бес)полезности
    /// </summary>
    public int Count { get; set; }

    /// <summary>
    /// Какие ID гомео-параметров фактически улучшило действие этого автоматизма
    /// </summary>
    public List<int> GomeoIdSuccesArr { get; set; } = new List<int>();
  }

  /// <summary>
  /// Система управления автоматизмами.
  /// </summary>
  /// <remarks>
  /// <b>Инвариант Belief=2 (штатный автоматизм на ветке):</b> среди автоматизмов с одинаковым
  /// <see cref="Automatizm.BranchID"/> ровно ноль или один может иметь <see cref="Automatizm.Belief"/> == 2.
  /// Назначение «штатного» только через <see cref="SetAutomatizmBelief(Automatizm, int)"/> с belief==2 — метод
  /// снимает Belief=2 только у других автоматизмов на той же ветке (ставит им 0), не трогая Belief 0 и 1,
  /// и обновляет кэш. Не предлагать и не вводить код с двумя Belief=2 на одной ветке и не присваивать Belief=2 полю напрямую.
  /// </remarks>
  public sealed class AutomatizmSystem : IDisposable
  {
    private readonly ReaderWriterLockSlim _lock = new ReaderWriterLockSlim();
    private bool _disposed = false;
    private readonly string _psychicDataPath;

    #region Инициализация

    private static AutomatizmSystem _instance;

    /// <summary>
    /// Глобальный экземпляр системы автоматизмов
    /// </summary>
    public static AutomatizmSystem Instance => _instance ??
        throw new InvalidOperationException("AutomatizmSystem не инициализирован. Вызовите InitializeInstance().");

    /// <summary>
    /// Флаг инициализации класса
    /// </summary>
    public static bool IsInitialized => _instance != null;

    /// <summary>
    /// Инициализирует глобальный экземпляр системы автоматизмов
    /// </summary>
    public static void InitializeInstance(string dataFolderPath = null)
    {
      if (_instance != null)
        throw new InvalidOperationException("AutomatizmSystem уже инициализирован.");

      _instance = new AutomatizmSystem(dataFolderPath);
    }

    private AutomatizmSystem(string dataFolderPath = null)
    {
      _psychicDataPath = IsidaDataPaths.ResolvePsychicSubmoduleFolder(dataFolderPath, "Automatism");

      try
      {
        EnsureDataDirectory();
        LoadAutomatizm();
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
        throw;
      }
    }

    /// <summary>
    /// Событие удаления автоматизма. Второй параметр — массовая очистка (не логировать).
    /// </summary>
    public event Action<int, bool> AutomatizmDeleted;

    /// <summary>
    /// Вызывает событие удаления автоматизма
    /// </summary>
    /// <param name="automatizmId">ID удалённого автоматизма</param>
    /// <param name="isMassCleanup">True при массовой очистке — подписчики не должны логировать</param>
    private void OnAutomatizmDeleted(int automatizmId, bool isMassCleanup = false)
    {
      AutomatizmDeleted?.Invoke(automatizmId, isMassCleanup);
    }

    /// <summary>
    /// Событие создания нового автоматизма. Поднимается вне блокировки после успешного
    /// добавления; при загрузке из файла (suppress-флаг _noWarningCreateShow) не поднимается.
    /// Подписчики из UI (Velum) обязаны маршалировать на свой поток.
    /// </summary>
    public event Action<int> AutomatizmCreated;

    /// <summary>
    /// Вызывает событие создания автоматизма
    /// </summary>
    /// <param name="automatizmId">ID созданного автоматизма</param>
    private void OnAutomatizmCreated(int automatizmId)
    {
      AutomatizmCreated?.Invoke(automatizmId);
    }

    #endregion

    #region Константы и поля

    private const string AutomatizmFileName = "automatizm";

    /// <summary>
    /// Все автоматизмы по ID
    /// </summary>
    private readonly Dictionary<int, Automatizm> _automatizmsById = new Dictionary<int, Automatizm>();

    /// <summary>
    /// Кэш: узел дерева (BranchID) → единственный штатный автоматизм (Belief=2) на этой ветке.
    /// Соответствует инварианту «не более одного Belief=2 на BranchID».
    /// </summary>
    private readonly Dictionary<int, Automatizm> _automatizmBelief2FromTreeNodeId = new Dictionary<int, Automatizm>();

    /// <summary>
    /// Автоматизмы, привязанные к ID образа действий с пульта
    /// (BranchID начинается с 1000000)
    /// </summary>
    private readonly Dictionary<int, List<Automatizm>> _automatizmFromActionId = new Dictionary<int, List<Automatizm>>();

    /// <summary>
    /// Автоматизмы, привязанные к ID фразы
    /// (BranchID начинается с 2000000)
    /// </summary>
    private readonly Dictionary<int, List<Automatizm>> _automatizmFromPhraseId = new Dictionary<int, List<Automatizm>>();

    /// <summary>
    /// Список удачных автоматизмов (Usefulness > 0)
    /// </summary>
    private readonly Dictionary<int, Automatizm> _automatizmSuccessFromId = new Dictionary<int, Automatizm>();

    /// <summary>
    /// ID последнего созданного автоматизма
    /// </summary>
    private int _lastAutomatizmId = 0;

    /// <summary>
    /// Не выдавать сообщение о новом автоматизме
    /// </summary>
    private bool _noWarningCreateShow = false;

    /// <summary>
    /// Быстрый поиск по (BranchID, ActionsImageID) для проверки уникальности (O(1) вместо перебора).
    /// </summary>
    private readonly Dictionary<(int BranchId, int ActionsImageId), int> _unicumBranchActionsToId = new Dictionary<(int, int), int>();

    /// <summary>
    /// Отключить логирование создания автоматизмов (для массовой загрузки из файла).
    /// Восстановить предыдущее значение по завершении загрузки.
    /// </summary>
    public void SetSuppressCreateLogging(bool suppress)
    {
      _noWarningCreateShow = suppress;
    }

    #endregion

    #region Образы действий (инвариант «нет образа — нет автоматизма»)

    /// <summary>
    /// Реестр образов действий. Нужен, чтобы автоматизм не создавался и не переживал загрузку
    /// со ссылкой на отсутствующий образ: такой автоматизм не может выполнить ни одного действия.
    /// Устанавливается из <c>IsidaEngine</c> (AGENTS.md: без <c>*.Instance</c> внутри логики).
    /// </summary>
    private ActionsImagesSystem _actionsImagesSystem;

    /// <summary>
    /// Вторичная инициализация: подключает реестр образов действий к системе автоматизмов.
    /// Вызывается из <c>IsidaEngine</c> после инициализации обеих систем; при подключении
    /// отбрасываются автоматизмы, загруженные из файла с висячей ссылкой на образ.
    /// </summary>
    /// <param name="actionsImagesSystem">Реестр образов действий; <c>null</c> — проверка отключается.</param>
    /// <exception cref="InvalidOperationException">Система автоматизмов не инициализирована.</exception>
    public static void InitializeWithActionsImages(ActionsImagesSystem actionsImagesSystem)
    {
      if (_instance == null)
        throw new InvalidOperationException("AutomatizmSystem должен быть инициализирован перед вызовом InitializeWithActionsImages");

      _instance.SetActionsImagesSystem(actionsImagesSystem);
    }

    /// <summary>
    /// Устанавливает реестр образов действий и чистит висячие ссылки, накопленные в файлах.
    /// </summary>
    /// <param name="actionsImagesSystem">Реестр образов действий; <c>null</c> — проверка отключается.</param>
    private void SetActionsImagesSystem(ActionsImagesSystem actionsImagesSystem)
    {
      _actionsImagesSystem = actionsImagesSystem;

      if (_actionsImagesSystem == null)
        return;

      DropAutomatizmsWithMissingActionsImages();
    }

    /// <summary>
    /// Проверяет, что образ действий существует (или что реестр образов не подключён).
    /// </summary>
    /// <param name="actionsImageId">ID образа действий.</param>
    /// <returns><c>true</c>, если образ найден либо реестр образов не подключён.</returns>
    private bool IsActionsImageAvailable(int actionsImageId)
    {
      if (_actionsImagesSystem == null)
        return true;

      return _actionsImagesSystem.GetActionsImage(actionsImageId) != null;
    }

    /// <summary>
    /// Удаляет автоматизмы, ссылающиеся на отсутствующие образы действий: рассинхрон
    /// <c>automatizm.dat</c> и <c>action_images.dat</c> не должен переживать перезапуск.
    /// </summary>
    private void DropAutomatizmsWithMissingActionsImages()
    {
      List<int> danglingIds = null;

      _lock.EnterWriteLock();
      try
      {
        foreach (var pair in _automatizmsById)
        {
          if (_actionsImagesSystem.GetActionsImage(pair.Value.ActionsImageID) != null)
            continue;

          if (danglingIds == null)
            danglingIds = new List<int>();

          danglingIds.Add(pair.Key);
        }
      }
      finally
      {
        _lock.ExitWriteLock();
      }

      if (danglingIds == null)
        return;

      // Удаление вне цикла по словарю: DeleteAutomatizm берёт собственный write-lock.
      foreach (int id in danglingIds)
      {
        Logger.Error($"Автоматизм Id={id} удалён при загрузке: образ действий отсутствует (рассинхрон action_images.dat)");
        DeleteAutomatizm(id);
      }
    }

    #endregion

    #region Управление автоматизмами

    /// <summary>
    /// Получает автоматизм по ID
    /// </summary>
    public Automatizm GetAutomatizmById(int id)
    {
      _lock.EnterReadLock();
      try
      {
        return _automatizmsById.TryGetValue(id, out var automatizm) ? automatizm : null;
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Получает все автоматизмы
    /// </summary>
    public List<Automatizm> GetAllAutomatizms()
    {
      _lock.EnterReadLock();
      try
      {
        return _automatizmsById.Values.ToList();
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Создает новый автоматизм или возвращает его, если такой уже есть
    /// </summary>
    public (int Id, Automatizm Automatizm) CreateNewAutomatizm(
        int branchId,
        int actionsImageId,
        bool checkUnicum = true)
    {
      return CreateNewAutomatizm(branchId, actionsImageId, checkUnicum, AutomatizmConsolidationService.AutomatizmCreationRole.Default);
    }

    /// <summary>
    /// Создаёт автоматизм с ролью зеркала (эхо S→S / «сдвиг» Sₙ₋₁→Sₙ) для стартовой полезности на 2–3 стадиях.
    /// Belief=2 (штатный) при необходимости задаётся отдельно через <see cref="SetAutomatizmBelief"/>.
    /// </summary>
    public (int Id, Automatizm Automatizm) CreateNewAutomatizm(
        int branchId,
        int actionsImageId,
        bool checkUnicum,
        AutomatizmConsolidationService.AutomatizmCreationRole role)
    {
      int evolutionStage = AppGlobalState.EvolutionStage;

      if (evolutionStage < 2)
        throw new InvalidOperationException("Автоматизмы доступны только начиная со стадии 2");

      int usefulness = AutomatizmConsolidationService.GetInitialUsefulness(role, evolutionStage);
      int count = AutomatizmConsolidationService.GetInitialCount(role, evolutionStage);

      if (actionsImageId == 0)
        return (0, null);

      // Инвариант: автоматизм без образа действий не имеет смысла — он не может выполнить ничего.
      // Отказ здесь не «фильтр симптома», а защита от записи в реестр ссылки, которую нечем разрешить.
      if (!IsActionsImageAvailable(actionsImageId))
      {
        Logger.Error($"CreateNewAutomatizm: отказ — образ действий ID={actionsImageId} не найден (ветка={branchId})");
        return (0, null);
      }

      // Явные учительские воздействия (поощрить / наказать): если хотя бы один ID настроен (>0),
      // создавать автоматизм по этому триггеру не разрешаем — это учительская команда, а не триггер для обучения.
      if (AppGlobalState.TeacherRewardInfluenceId > 0 || AppGlobalState.TeacherPunishInfluenceId > 0)
      {
        if (AppGlobalState.CurrentStimulusActionIdList != null)
        {
          foreach (int actionId in AppGlobalState.CurrentStimulusActionIdList)
          {
            if (AppGlobalState.IsTeacherInfluenceId(actionId))
            {
              Logger.Info($"CreateNewAutomatizm: пропущен (учительское воздействие) actionId={actionId}");
              return (0, null);
            }
          }
        }
      }

      if (checkUnicum)
      {
        var existing = CheckUnicumMotorsAutomatizm(branchId, actionsImageId);
        if (existing.Automatizm != null)
          return existing;
      }

      Automatizm created = null;

      _lock.EnterWriteLock();
      try
      {
        _lastAutomatizmId++;
        var id = _lastAutomatizmId;
        var automatizm = new Automatizm
        {
          ID = id,
          BranchID = branchId,
          ActionsImageID = actionsImageId,
          Energy = 5,
          Usefulness = usefulness,
          Belief = 0,
          Count = count
        };

        _automatizmsById[id] = automatizm;
        _unicumBranchActionsToId[(branchId, actionsImageId)] = id;

        // Добавляем в соответствующие коллекции
        if (branchId > 1000000 && branchId < 2000000)
        {
          var imgId = branchId - 1000000;
          if (!_automatizmFromActionId.ContainsKey(imgId))
            _automatizmFromActionId[imgId] = new List<Automatizm>();
          _automatizmFromActionId[imgId].Add(automatizm);
        }
        else if (branchId > 2000000)
        {
          var imgId = branchId - 2000000;
          if (!_automatizmFromPhraseId.ContainsKey(imgId))
            _automatizmFromPhraseId[imgId] = new List<Automatizm>();
          _automatizmFromPhraseId[imgId].Add(automatizm);
        }

        if (!_noWarningCreateShow)
          Logger.Info($"Создан новый автоматизм Id={automatizm.ID}");

        created = automatizm;
      }
      finally
      {
        _lock.ExitWriteLock();
      }

      // Событие вне write-lock (по образцу ConditionedReflexesSystem): подписчик может
      // читать словари системы. Загрузка из файла (suppress) — не шумим.
      if (created != null && !_noWarningCreateShow)
      {
        try
        {
          OnAutomatizmCreated(created.ID);
          ShortLogChannel.WriteBlock("АВТОМАТИЗМ СОЗДАН:",
              $"ID {created.ID}, ActionsImage={created.ActionsImageID}, " +
              "полезность=" + $"{created.Usefulness}, ветка={created.BranchID}");
        }
        catch (Exception ex)
        {
          Logger.Error(ex.Message);
        }
      }

      return (created.ID, created);
    }

    /// <summary>
    /// Смещение BranchID автоматизмов, привязанных к фразе (ветка «фраза → мотор»).
    /// Согласуется с <see cref="GetAutomatizmBeliefFromPhraseId"/> и с разбором BranchID
    /// в <c>PsychicSystem</c> (BranchID &gt; 2000000 — фраза).
    /// </summary>
    private const int PhraseBranchOffset = 2000000;

    /// <summary>
    /// Создаёт сдвиг-автоматизм, привязанный к фразе (ТЗ CadOps R11): ретроспективное
    /// доучивание «узел <c>CadOpPhrases</c> → образ действий» по логу завершённой сессии.
    /// Ветка привязки — <c>PhraseBranchOffset + phraseId</c>; начальные роль/полезность/надёжность
    /// задаёт <see cref="CreateNewAutomatizm(int, int, bool, AutomatizmConsolidationService.AutomatizmCreationRole)"/>
    /// по роли <c>Shift</c> и стадии эволюции.
    /// </summary>
    /// <param name="phraseId">ID узла дерева фраз (<c>CadOpPhrases</c>); 0 — отказ.</param>
    /// <param name="actionsImageId">ID образа действий (рецепт дельты); 0 — отказ.</param>
    /// <param name="evolutionStage">Стадия эволюции, на которой создаётся автоматизм; &lt; 2 — отказ.</param>
    /// <returns>ID созданного (или уже существующего) автоматизма; 0 — если автоматизм не создан.</returns>
    /// <remarks>
    /// Маппинг «фраза → ветка дерева автоматизмов» выполняет хост (Velum): движок не знает
    /// происхождения фразы и получает уже готовый <c>phraseId</c> из реестра provenance.
    /// Дубликаты не отсеиваются (<c>checkUnicum: false</c>): повторный разбор той же сессии
    /// обязан вернуть новый сдвиг на том же образе, иначе цепочка не пересоберётся.
    /// </remarks>
    public int CreateShiftAutomatizm(int phraseId, int actionsImageId, int evolutionStage)
    {
      if (phraseId <= 0 || actionsImageId <= 0)
        return 0;

      if (evolutionStage < 2)
      {
        Logger.Info($"CreateShiftAutomatizm: пропущен (стадия {evolutionStage} < 2) " +
            $"phraseId={phraseId}, actionsImageId={actionsImageId}");
        return 0;
      }

      var (id, automatizm) = CreateNewAutomatizm(
          PhraseBranchOffset + phraseId,
          actionsImageId,
          checkUnicum: false,
          AutomatizmConsolidationService.AutomatizmCreationRole.Shift);

      if (automatizm == null)
        return 0;

      Logger.Info($"CreateShiftAutomatizm: сдвиг Id={id} на фразе {phraseId} " +
          $"(образ={actionsImageId}, стадия={evolutionStage}, полезность={automatizm.Usefulness})");

      return id;
    }

    #region Живой сдвиг стадии 3 (PLAN-4 D22)

    private AutomatizmTreeSystem _automatizmTreeSystem;
    private PerceptionImagesSystem _perceptionImagesSystem;

    /// <summary>
    /// Вторичная инициализация системы автоматизмов для живого сдвига (PLAN-4 D22):
    /// дерево автоматизмов и образы восприятия. Вызывается из <c>IsidaEngine</c> после
    /// инициализации обеих систем (AGENTS.md: без <c>*.Instance</c> внутри логики).
    /// </summary>
    /// <param name="automatizmTreeSystem">Дерево автоматизмов; <c>null</c> — живые сдвиги отключены.</param>
    /// <param name="perceptionImagesSystem">Система образов восприятия; <c>null</c> — живые сдвиги отключены.</param>
    public static void InitializeWithCadShift(
        AutomatizmTreeSystem automatizmTreeSystem,
        PerceptionImagesSystem perceptionImagesSystem)
    {
      if (_instance == null)
        throw new InvalidOperationException("AutomatizmSystem должен быть инициализирован перед вызовом InitializeWithCadShift");

      _instance.SetCadShiftDependencies(automatizmTreeSystem, perceptionImagesSystem);
    }

    /// <summary>
    /// Устанавливает зависимости живого сдвига (дерево и образы восприятия).
    /// </summary>
    /// <param name="automatizmTreeSystem">Дерево автоматизмов.</param>
    /// <param name="perceptionImagesSystem">Система образов восприятия.</param>
    private void SetCadShiftDependencies(
        AutomatizmTreeSystem automatizmTreeSystem,
        PerceptionImagesSystem perceptionImagesSystem)
    {
      if (automatizmTreeSystem == null || perceptionImagesSystem == null)
        return;

      _automatizmTreeSystem = automatizmTreeSystem;
      _perceptionImagesSystem = perceptionImagesSystem;
    }

    /// <summary>
    /// Создаёт живой сдвиг стадии 3 (PLAN-4 D22): автоматизм «контекст prev-образа → рецепт
    /// текущего шага». Контекст условий читается из образа восприятия
    /// <paramref name="prevPerceptionImageId"/> (в первую очередь <c>CadPhraseId</c>), остальные
    /// уровни условий приходят параметрами — их вычисляет активация
    /// (<c>PsychicSystem.SensorActivation</c>) тем же преобразованием, которым строится
    /// вектор условий стимула, иначе кросс-канальный гейт <c>HasCadPhraseInBranch</c> не пропустит матчинг.
    /// </summary>
    /// <param name="prevPerceptionImageId">ID предыдущего CadOps-образа; 0 — отказ.</param>
    /// <param name="currentActionsImageId">ID образа действий — рецепт текущего шага; 0 — отказ.</param>
    /// <param name="evolutionStage">Стадия эволюции; &lt; 2 — отказ (стадия 2 — только образы, D21).</param>
    /// <param name="baseId">Базовое состояние (как при активации стимула).</param>
    /// <param name="emotionId">ID образа эмоций (как при активации стимула).</param>
    /// <param name="toneMoodId">ID тона и настроения (как при активации стимула).</param>
    /// <param name="visualColorId">
    /// Код зрительного канала стимула (как при активации): у CAD-стимула это цвет активного документа
    /// SolidWorks. Уровень VisualID входит в 9 условий матчинга, поэтому узел сдвига обязан нести
    /// тот же цвет, что и стимул, иначе он недостижим для активации (случай 124 / E186).
    /// </param>
    /// <returns>ID созданного (или уже существующего) автоматизма; 0 — если автоматизм не создан.</returns>
    /// <remarks>
    /// Узел ветки создаётся/находится по 9 условиям с <c>cadPhraseId = prev.CadPhraseId</c> и
    /// <c>visualID = visualColorId</c> (уровни activity/simbol/verb/command — нулевые:
    /// CAD-стимул этих модальностей не несёт).
    /// Роль <c>Shift</c> задаёт стадийную полезность/надёжность (<see cref="AutomatizmConsolidationService"/>).
    /// Дубликаты не отсеиваются (<c>checkUnicum: false</c>) — повторное «Послать» с тем же контекстом
    /// обязано вернуть новый сдвиг, иначе обучение не накапливается.
    /// </remarks>
    public int CreateShiftAutomatizmWithContext(
        int prevPerceptionImageId,
        int currentActionsImageId,
        int evolutionStage,
        int baseId,
        int emotionId,
        int toneMoodId,
        int visualColorId = AgentVisualColor.White)
    {
      if (prevPerceptionImageId <= 0 || currentActionsImageId <= 0)
      {
        Logger.Info($"CreateShiftAutomatizmWithContext: пропущен (пустой контекст) " +
            $"prevPerceptionImageId={prevPerceptionImageId}, currentActionsImageId={currentActionsImageId}, " +
            $"стадия={evolutionStage}");
        return 0;
      }

      if (evolutionStage < 2)
      {
        Logger.Info($"CreateShiftAutomatizmWithContext: пропущен (стадия {evolutionStage} < 2) " +
            $"prevPerceptionImageId={prevPerceptionImageId}, currentActionsImageId={currentActionsImageId}");
        return 0;
      }

      if (_automatizmTreeSystem == null || _perceptionImagesSystem == null)
      {
        Logger.Warning("CreateShiftAutomatizmWithContext: зависимости живого сдвига не установлены");
        return 0;
      }

      var prevImage = _perceptionImagesSystem.GetPerceptionImageById(prevPerceptionImageId);
      if (prevImage == null)
      {
        Logger.Info($"CreateShiftAutomatizmWithContext: пропущен (prev-образ не найден) " +
            $"prevPerceptionImageId={prevPerceptionImageId}");
        return 0;
      }

      int cadPhraseId = prevImage.CadPhraseId;
      if (cadPhraseId <= 0)
      {
        Logger.Info($"CreateShiftAutomatizmWithContext: пропущен (prev-образ без CadPhraseId) " +
            $"prevPerceptionImageId={prevPerceptionImageId}");
        return 0;
      }

      // Ветку ищем по тому же вектору условий, что кладёт активация (включая цвет документа),
      // иначе сдвиг повесится на «свой» узел, а активация пойдёт по другой ветке (случай 124 / E186).
      if (!AgentVisualColor.IsValidCode(visualColorId))
        visualColorId = AgentVisualColor.White;

      int nodeId = _automatizmTreeSystem.FindOrCreateNodeByCondition(
          baseId, emotionId, 0, toneMoodId, 0, 0, 0, visualColorId, cadPhraseId);
      if (nodeId <= 0)
      {
        Logger.Info($"CreateShiftAutomatizmWithContext: пропущен (узел не создан) cadPhraseId={cadPhraseId}");
        return 0;
      }

      var (id, automatizm) = CreateNewAutomatizm(
          nodeId,
          currentActionsImageId,
          checkUnicum: false,
          AutomatizmConsolidationService.AutomatizmCreationRole.Shift);

      if (automatizm == null)
        return 0;

      // Живой сдвиг обязан быть штатным на своём узле (Belief=2), иначе на узле с уже существующим
      // штатным (например зеркальным сдвигом стадии 3) выбор в PsychicSystem.GetAutomatizmFromNode
      // уйдёт в «лучший по полезности» и вернёт чужой автоматизм — сдвиг останется в тени и не
      // будет исполняться по CAD-стимулу. Инвариант «один штатный на ветку» обеспечивает
      // SetAutomatizmBelief: он снимает Belief=2 с прочих автоматизмов этого же узла.
      // Гейт по стадии — потому что SetAutomatizmBelief бросает на стадии < 2 (там сдвигов нет вовсе).
      if (AppGlobalState.EvolutionStage >= 2)
        SetAutomatizmBelief(automatizm, 2);

      Logger.Info($"CreateShiftAutomatizmWithContext: сдвиг Id={id} на узле {nodeId} " +
          $"(cadPhraseId={cadPhraseId}, образ={currentActionsImageId}, стадия={evolutionStage}, " +
          $"цвет={visualColorId}, полезность={automatizm.Usefulness}, belief={automatizm.Belief})");

      return id;
    }

    #endregion

    /// <summary>
    /// Создает дубликат автоматизма
    /// </summary>
    public (int Id, Automatizm Automatizm) CreateDuplicateAutomatizm(int branchId, Automatizm source)
    {
      if (source == null)
        return (0, null);

      return CreateNewAutomatizm(branchId, source.ActionsImageID, false);
    }

    /// <summary>
    /// Проверяет уникальность автоматизма по сочетанию BranchID и ActionsImageID (O(1) по индексу).
    /// </summary>
    private (int Id, Automatizm Automatizm) CheckUnicumMotorsAutomatizm(int branchId, int actionsImageId)
    {
      var key = (branchId, actionsImageId);
      _lock.EnterUpgradeableReadLock();
      try
      {
        if (_unicumBranchActionsToId.TryGetValue(key, out int existingId) &&
            _automatizmsById.TryGetValue(existingId, out var existing))
          return (existingId, existing);

        foreach (var kvp in _automatizmsById)
        {
          if (kvp.Value.BranchID == branchId && kvp.Value.ActionsImageID == actionsImageId)
          {
            _lock.EnterWriteLock();
            try
            {
              _unicumBranchActionsToId[key] = kvp.Key;
            }
            finally
            {
              _lock.ExitWriteLock();
            }
            return (kvp.Key, kvp.Value);
          }
        }
        return (0, null);
      }
      finally
      {
        _lock.ExitUpgradeableReadLock();
      }
    }

    /// <summary>
    /// Устанавливает уверенность (Belief) для автоматизма.
    /// </summary>
    /// <remarks>
    /// При <paramref name="belief"/> == 2 гарантируется инвариант: у прочих автоматизмов с тем же
    /// <see cref="Automatizm.BranchID"/>, у которых было <see cref="Automatizm.Belief"/> == 2, оно сбрасывается в 0;
    /// автоматизмы с Belief 0 или 1 на этой ветке не изменяются. Единственный поддерживаемый способ назначить штатного.
    /// </remarks>
    public void SetAutomatizmBelief(Automatizm automatizm, int belief)
    {
      if (AppGlobalState.EvolutionStage < 2)
        throw new InvalidOperationException("Автоматизмы доступны только начиная со стадии 2");

      if (automatizm == null)
        return;

      try
      {
        _lock.EnterWriteLock();
        try
        {
          SetAutomatizmBeliefCore(automatizm, belief);
        }
        finally
        {
          _lock.ExitWriteLock();
        }
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
        throw;
      }
    }

    /// <summary>
    /// Вызывать после изменения <see cref="Automatizm.Usefulness"/> у автоматизма (например по оценке результата):
    /// если штатный на ветке (Belief=2) получил Usefulness &lt; 0, снимает штатность и назначает нового штатного
    /// среди автоматизмов той же ветки с Usefulness &gt;= 0 (максимум Count, затем Usefulness; при равенстве — меньший ID).
    /// </summary>
    public void AfterAutomatizmUsefulnessUpdated(int automatizmId)
    {
      if (AppGlobalState.EvolutionStage < 2)
        return;

      try
      {
        _lock.EnterWriteLock();
        try
        {
          if (!_automatizmsById.TryGetValue(automatizmId, out var automatizm))
            return;

          int branchId = automatizm.BranchID;
          ReconcileStaffAfterNegativeUsefulnessNoLock(branchId);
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
    /// Без внешней блокировки: логика <see cref="SetAutomatizmBelief"/> и кэша Belief=2.
    /// </summary>
    private void SetAutomatizmBeliefCore(Automatizm automatizm, int belief)
    {
      if (belief == 2)
      {
        // Только бывшие штатные (Belief=2) на этой ветке снимаем в 0; Belief 0 и 1 не трогаем.
        foreach (var kvp in _automatizmsById)
        {
          if (kvp.Value.BranchID == automatizm.BranchID && kvp.Value.Belief == 2 && kvp.Value.ID != automatizm.ID)
            kvp.Value.Belief = 0;
        }

        _automatizmBelief2FromTreeNodeId[automatizm.BranchID] = automatizm;
      }
      else if (automatizm.Belief == 2 && belief != 2)
      {
        if (_automatizmBelief2FromTreeNodeId.TryGetValue(automatizm.BranchID, out var cached) &&
            cached != null && cached.ID == automatizm.ID)
          _automatizmBelief2FromTreeNodeId.Remove(automatizm.BranchID);
      }

      automatizm.Belief = belief;
    }

    /// <summary>
    /// Без внешней блокировки: снять штатного с ветки при Usefulness &lt; 0 и выбрать нового по правилам конкурса.
    /// </summary>
    private void ReconcileStaffAfterNegativeUsefulnessNoLock(int branchId)
    {
      Automatizm staffBelief2 = null;
      if (_automatizmBelief2FromTreeNodeId.TryGetValue(branchId, out var cached) &&
          cached != null && cached.BranchID == branchId && cached.Belief == 2)
        staffBelief2 = cached;

      if (staffBelief2 == null)
      {
        foreach (var a in _automatizmsById.Values)
        {
          if (a.BranchID == branchId && a.Belief == 2)
          {
            staffBelief2 = a;
            break;
          }
        }
      }

      if (staffBelief2 == null || staffBelief2.Usefulness >= 0)
        return;

      SetAutomatizmBeliefCore(staffBelief2, 0);

      var best = _automatizmsById.Values
          .Where(a => a.BranchID == branchId && a.Usefulness >= 0)
          .OrderByDescending(a => a.Count)
          .ThenByDescending(a => a.Usefulness)
          .ThenBy(a => a.ID)
          .FirstOrDefault();

      if (best != null)
        SetAutomatizmBeliefCore(best, 2);
    }

    /// <summary>
    /// Удаляет автоматизм
    /// </summary>
    public void DeleteAutomatizm(int id)
    {
      _lock.EnterWriteLock();
      try
      {
        if (!_automatizmsById.TryGetValue(id, out var automatizm))
          return;

        _automatizmsById.Remove(id);
        _automatizmSuccessFromId.Remove(id);
        _unicumBranchActionsToId.Remove((automatizm.BranchID, automatizm.ActionsImageID));

        // Нельзя снимать штатный Belief=2 с ветки при удалении «запасного» автоматизма — иначе
        // GetBelief2AutomatizmFromTreeId даёт null и GetAutomatizmFromNode выбирает не тот автоматизм
        // (ничья по Usefulness на ст.3), ломая зеркало/сдвиг.
        if (_automatizmBelief2FromTreeNodeId.TryGetValue(automatizm.BranchID, out var belief2Cached) &&
            belief2Cached != null && belief2Cached.ID == automatizm.ID)
        {
          _automatizmBelief2FromTreeNodeId.Remove(automatizm.BranchID);
          // При корректных данных на ветке не более одного Belief=2; при дублях в файле/памяти — первый найденный.
          foreach (var kvp in _automatizmsById)
          {
            if (kvp.Value.BranchID == automatizm.BranchID && kvp.Value.Belief == 2)
            {
              _automatizmBelief2FromTreeNodeId[automatizm.BranchID] = kvp.Value;
              break;
            }
          }
        }

        if (automatizm.BranchID > 1000000 && automatizm.BranchID < 2000000)
        {
          var imgId = automatizm.BranchID - 1000000;
          if (_automatizmFromActionId.ContainsKey(imgId))
          {
            _automatizmFromActionId[imgId].Remove(automatizm);
            if (_automatizmFromActionId[imgId].Count == 0)
              _automatizmFromActionId.Remove(imgId);
          }
        }
        else if (automatizm.BranchID > 2000000)
        {
          var imgId = automatizm.BranchID - 2000000;
          if (_automatizmFromPhraseId.ContainsKey(imgId))
          {
            _automatizmFromPhraseId[imgId].Remove(automatizm);
            if (_automatizmFromPhraseId[imgId].Count == 0)
              _automatizmFromPhraseId.Remove(imgId);
          }
        }
        OnAutomatizmDeleted(id);
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    /// <summary>
    /// Удалить все автоматизмы и полностью очистить дерево автоматизмов
    /// </summary>
    public bool DeleteAllAutomatizm()
    {
      _lock.EnterWriteLock();
      try
      {
        // Не выходить при стадии < 2: при откате на 1–0 автоматизмы не исполняются, но записи могли остаться
        // (EvolutionStageService.ClearStageDataOnlyForScenarioPreRun и шаг вниз по стадиям должны реально очищать ОЗУ/файлы).

        var deletedAutomatizmIds = _automatizmsById.Keys.ToList();

        bool removed = true;
        foreach (var atmzId in deletedAutomatizmIds)
        {
          var automatizm = _automatizmsById[atmzId];
          removed = _automatizmsById.Remove(atmzId);

          if (removed)
            OnAutomatizmDeleted(atmzId, isMassCleanup: true);
          else
            break;
        }

        if (removed)
        {
          _lastAutomatizmId = 0;
          _automatizmSuccessFromId.Clear();
          _automatizmBelief2FromTreeNodeId.Clear();
          _unicumBranchActionsToId.Clear();
          _automatizmFromActionId.Clear();
          _automatizmFromPhraseId.Clear();

          if (AutomatizmTreeSystem.IsInitialized)
          {
            Logger.Info("Выполняется полная очистка дерева автоматизмов");
            bool treeCleared = AutomatizmTreeSystem.Instance.ClearTree();
            if (treeCleared)
              Logger.Info("Дерево автоматизмов успешно очищено");
            else
              Logger.Error("Не удалось полностью очистить дерево автоматизмов");
          }
        }

        return removed;
      }
      catch (Exception ex)
      {
        Logger.Error($"Ошибка при очистке автоматизмов: {ex.Message}");
        return false;
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    #endregion

    #region Поиск и получение автоматизмов

    /// <summary>
    /// Получает список всех автоматизмов для ID узла дерева
    /// </summary>
    public List<Automatizm> GetMotorsAutomatizmListFromTreeId(int nodeId)
    {
      _lock.EnterReadLock();
      try
      {
        return _automatizmsById.Values
            .Where(a => a.BranchID == nodeId)
            .ToList();
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Проверяет, есть ли штатный автоматизм для узла дерева
    /// </summary>
    public bool ExistsAutomatizmForThisNodeId(int nodeId)
    {
      _lock.EnterReadLock();
      try
      {
        return _automatizmBelief2FromTreeNodeId.ContainsKey(nodeId);
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Получает штатный автоматизм для узла дерева (Belief=2), при инварианте «один штатный на ветку».
    /// </summary>
    public Automatizm GetBelief2AutomatizmFromTreeId(int nodeId)
    {
      _lock.EnterReadLock();
      try
      {
        return _automatizmBelief2FromTreeNodeId.TryGetValue(nodeId, out var automatizm) ? automatizm : null;
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Получает штатный автоматизм для образа действий
    /// </summary>
    public Automatizm GetAutomatizmBeliefFromActionId(int actionId)
    {
      _lock.EnterReadLock();
      try
      {
        if (!_automatizmFromActionId.TryGetValue(actionId, out var automatizms))
          return null;

        return automatizms.FirstOrDefault(a => a.Belief == 2);
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Получает штатный автоматизм для фразы
    /// </summary>
    public Automatizm GetAutomatizmBeliefFromPhraseId(int phraseId)
    {
      _lock.EnterReadLock();
      try
      {
        if (!_automatizmFromPhraseId.TryGetValue(phraseId, out var automatizms))
          return null;

        return automatizms.FirstOrDefault(a => a.Belief == 2);
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Получает список успешных автоматизмов (Usefulness > 0)
    /// </summary>
    public List<Automatizm> GetSuccessAutomatizms()
    {
      _lock.EnterReadLock();
      try
      {
        return _automatizmSuccessFromId.Values.ToList();
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Получает автоматизм для узла дерева (лучший подходящий)
    /// </summary>
    public Automatizm GetAutomatizmFromNodeId(int nodeId)
    {
      _lock.EnterReadLock();
      try
      {
        return GetAutomatizmFromNodeIdUnsafe(nodeId);
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Получает автоматизм для узла дерева; только при уже удерживаемой блокировке чтения/записи <see cref="_lock"/>.
    /// </summary>
    private Automatizm GetAutomatizmFromNodeIdUnsafe(int nodeId)
    {
      try
      {
        // Без повторного входа в _lock (иначе взаимоблокировка при вызове из GetAutomatizmFromNodeId).
        _automatizmBelief2FromTreeNodeId.TryGetValue(nodeId, out var belief2);
        if (belief2 != null && belief2.Usefulness >= 0)
          return belief2;

        var automatizms = _automatizmsById.Values.Where(a => a.BranchID == nodeId).ToList();
        if (automatizms.Count == 0)
          return null;

        return automatizms
            .Where(a => a.Usefulness >= 0)
            .OrderByDescending(a => a.Usefulness)
            .ThenByDescending(a => a.Count)
            .FirstOrDefault();
      }
      catch(Exception ex)
      {
        Logger.Error(ex.Message);
        return null;
      }

    }

    #endregion

    #region Работа с цепочками автоматизмов

    private AutomatizmChainsSystem _automatizmChainsSystem;

    /// <summary>
    /// Инициализация системы цепочек автоматизмов
    /// </summary>
    public static void InitializeWithChains(AutomatizmChainsSystem automatizmChainsSystem)
    {
      if (_instance == null)
        throw new InvalidOperationException("AutomatizmSystem должен быть инициализирован перед вызовом InitializeWithChains");

      if (automatizmChainsSystem == null)
        throw new ArgumentNullException(nameof(automatizmChainsSystem));

      _instance.SetAutomatizmChainsSystem(automatizmChainsSystem);
    }

    /// <summary>
    /// Устанавливает систему цепочек автоматизмов после инициализации
    /// </summary>
    private void SetAutomatizmChainsSystem(AutomatizmChainsSystem automatizmChainsSystem)
    {
      if (_automatizmChainsSystem != null)
        throw new InvalidOperationException("AutomatizmChainsSystem уже установлена");

      _automatizmChainsSystem = automatizmChainsSystem;
      _automatizmChainsSystem.AutomatizmChainDeleted += OnAutomatizmChainDeleted;
    }

    /// <summary>
    /// Обработчик удаления цепочки автоматизмов
    /// </summary>
    private void OnAutomatizmChainDeleted(int chainId)
    {
      _lock.EnterWriteLock();
      try
      {
        // Очищаем ссылки на удаленную цепочку во всех автоматизмах
        foreach (var automatizm in _automatizmsById.Values)
        {
          if (automatizm.NextID == chainId)
          {
            automatizm.NextID = 0;
          }
        }
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    /// <summary>
    /// Получает автоматизм по ID (включая проверку на существование цепочки)
    /// </summary>
    public Automatizm GetAutomatizmByIdWithChain(int id)
    {
      var automatizm = GetAutomatizmById(id);
      if (automatizm != null && automatizm.NextID > 0)
      {
        // Проверяем существование цепочки
        if (_automatizmChainsSystem != null)
        {
          var chain = _automatizmChainsSystem.GetChain(automatizm.NextID);
          if (chain == null)
          {
            automatizm.NextID = 0; // Цепочка не существует
          }
        }
      }
      return automatizm;
    }

    /// <summary>
    /// Получает информацию о цепочке, связанной с автоматизмом
    /// </summary>
    public (bool HasChain, int ChainId) GetAutomatizmChainInfo(int automatizmId)
    {
      var automatizm = GetAutomatizmById(automatizmId);
      if (automatizm == null || automatizm.NextID <= 0)
        return (false, 0);

      return (true, automatizm.NextID);
    }

    /// <summary>
    /// Привязывает цепочку к автоматизму
    /// </summary>
    public bool AttachChainToAutomatizm(int automatizmId, int chainId)
    {
      var automatizm = GetAutomatizmById(automatizmId);
      if (automatizm == null)
        return false;

      automatizm.NextID = chainId;
      return true;
    }

    /// <summary>
    /// Отвязывает цепочку от автоматизма
    /// </summary>
    public bool DetachChainFromAutomatizm(int automatizmId)
    {
      var automatizm = GetAutomatizmById(automatizmId);
      if (automatizm == null)
        return false;

      automatizm.NextID = 0;
      return true;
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

    internal string GetAutomatizmFilePath()
    {
      return Path.Combine(_psychicDataPath, $"{AutomatizmFileName}.dat");
    }

    /// <summary>
    /// Загружает автоматизмы из файла
    /// </summary>
    private void LoadAutomatizm()
    {
      if (AppGlobalState.EvolutionStage < 2)
      {
        InitializeAutomatizms();
        return;
      }

      string filePath = GetAutomatizmFilePath();

      // Если файл не существует или невалиден, создаем новый
      if (!File.Exists(filePath) || !FileValidator.IsValidAutomatizmFile(filePath))
      {
        try
        {
          EnsureDataDirectory();
          var lines = new List<string>
            {
                FileValidator.FileHeaders.AutomatizmFormat,
                FileValidator.FileHeaders.AutomatizmFields1,
                FileValidator.FileHeaders.AutomatizmFields2,
                FileValidator.FileHeaders.AutomatizmFields3,
                FileValidator.FileHeaders.AutomatizmFields4,
                FileValidator.FileHeaders.AutomatizmFields5,
                FileValidator.FileHeaders.AutomatizmFields6,
                FileValidator.FileHeaders.AutomatizmFields7,
                FileValidator.FileHeaders.AutomatizmFields8,
                FileValidator.FileHeaders.AutomatizmFields9
            };

          File.WriteAllLines(filePath, lines);
          InitializeAutomatizms();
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
        InitializeAutomatizms();

        var saveNoWarningCreateShow = _noWarningCreateShow;
        _noWarningCreateShow = true;

        // Пропускаем строки заголовков (первые 10 строк)
        int lineNumber = 0;
        foreach (var line in File.ReadLines(filePath))
        {
          lineNumber++;
          if (lineNumber <= 10) // Пропускаем 10 строк заголовков
            continue;

          var trimmedLine = line.Trim();
          if (string.IsNullOrWhiteSpace(trimmedLine) || trimmedLine.StartsWith("#"))
            continue;

          var parts = trimmedLine.Split('|');
          if (parts.Length < 8)
            continue;

          if (!int.TryParse(parts[0], out int id))
            continue;

          if (!int.TryParse(parts[1], out int branchId))
            continue;

          if (!int.TryParse(parts[2], out int usefulness))
            usefulness = 0;

          if (!int.TryParse(parts[3], out int actionsImageId))
            continue;

          if (!int.TryParse(parts[4], out int nextId))
            nextId = 0;

          if (!int.TryParse(parts[5], out int energy))
            energy = 5;

          if (!int.TryParse(parts[6], out int belief))
            belief = 0;

          if (!int.TryParse(parts[7], out int count))
            count = 0;

          var gomeoIdSuccesArr = new List<int>();
          if (parts.Length > 8 && !string.IsNullOrWhiteSpace(parts[8]))
          {
            var gomeoParts = parts[8].Split(',');
            foreach (var part in gomeoParts)
            {
              if (int.TryParse(part.Trim(), out int gomeoId))
                gomeoIdSuccesArr.Add(gomeoId);
            }
          }

          // Создаем без блокировки для загрузки
          var (newId, automatizm) = CreateNewAutomatizm(branchId, actionsImageId, false);
          if (automatizm != null && newId == id)
          {
            automatizm.Usefulness = usefulness;
            automatizm.NextID = nextId;
            automatizm.Energy = energy;
            automatizm.Count = count;
            automatizm.GomeoIdSuccesArr = gomeoIdSuccesArr;

            SetAutomatizmBelief(automatizm, belief);

            if (usefulness > 0)
              _automatizmSuccessFromId[id] = automatizm;
          }
        }

        _lock.EnterWriteLock();
        try
        {
          var branchIds = new HashSet<int>(_automatizmsById.Values.Select(a => a.BranchID));
          foreach (var bid in branchIds)
            ReconcileStaffAfterNegativeUsefulnessNoLock(bid);
        }
        finally
        {
          _lock.ExitWriteLock();
        }

        _noWarningCreateShow = saveNoWarningCreateShow;
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
        throw;
      }
    }

    /// <summary>
    /// Инициализирует структуры автоматизмов
    /// </summary>
    private void InitializeAutomatizms()
    {
      _automatizmsById.Clear();
      _lastAutomatizmId = 0;
      _unicumBranchActionsToId.Clear();
      _automatizmBelief2FromTreeNodeId.Clear();
      _automatizmFromActionId.Clear();
      _automatizmFromPhraseId.Clear();
      _automatizmSuccessFromId.Clear();
    }

    /// <summary>
    /// Сохраняет автоматизмы в файл
    /// </summary>
    public (bool Success, string ErrorMessage) SaveAutomatizm()
    {
      _lock.EnterReadLock();
      try
      {
        return SaveAutomatizmNoLock();
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Сохраняет автоматизмы в файл (без блокировки)
    /// </summary>
    private (bool Success, string ErrorMessage) SaveAutomatizmNoLock()
    {
      if (AppGlobalState.EvolutionStage < 2)
        return (true, null);

      try
      {
        var lines = new List<string>
        {
            FileValidator.FileHeaders.AutomatizmFormat,
            FileValidator.FileHeaders.AutomatizmFields1,
            FileValidator.FileHeaders.AutomatizmFields2,
            FileValidator.FileHeaders.AutomatizmFields3,
            FileValidator.FileHeaders.AutomatizmFields4,
            FileValidator.FileHeaders.AutomatizmFields5,
            FileValidator.FileHeaders.AutomatizmFields6,
            FileValidator.FileHeaders.AutomatizmFields7,
            FileValidator.FileHeaders.AutomatizmFields8,
            FileValidator.FileHeaders.AutomatizmFields9
        };

        foreach (var kvp in _automatizmsById.OrderBy(x => x.Key))
        {
          var v = kvp.Value;
          var line = $"{v.ID}|{v.BranchID}|{v.Usefulness}|{v.ActionsImageID}|" +
                     $"{v.NextID}|{v.Energy}|{v.Belief}|{v.Count}|";

          if (v.GomeoIdSuccesArr != null && v.GomeoIdSuccesArr.Count > 0)
          {
            line += string.Join(",", v.GomeoIdSuccesArr);
          }

          lines.Add(line);
        }

        var result = FileValidator.SafeSaveFile(
            GetAutomatizmFilePath(),
            lines,
            content => FileValidator.IsValidAutomatizmFile(string.Join(Environment.NewLine, content)),
            minLinesCount: 10,
            fileDescription: "автоматизмов");

        return result;
      }
      catch (Exception ex)
      {
        return (false, ex.Message);
      }
    }

    #endregion

    #region IDisposable

    /// <summary>
    /// Освобождает ресурсы, используемые объектом AutomatizmSystem
    /// </summary>
    public void Dispose()
    {
      if (_disposed) return;
      try
      {
        if (AppGlobalState.EvolutionStage >= 2)
          SaveAutomatizm();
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