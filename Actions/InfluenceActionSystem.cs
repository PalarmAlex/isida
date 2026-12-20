using ISIDA.Common;
using ISIDA.Gomeostas;
using ISIDA.Psychic.Automatism;
using ISIDA.Reflexes;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using static ISIDA.Gomeostas.GomeostasSystem;

namespace ISIDA.Actions
{
  /// <summary>
  /// Система управления внешними воздействиями на симбионта
  /// </summary>
  public sealed class InfluenceActionSystem : IDisposable
  {
    private readonly ReaderWriterLockSlim _lock = new ReaderWriterLockSlim();
    private PerceptionImagesSystem _perceptionImagesSystem;
    private InfluenceActionsImagesSystem _influenceActionsImagesSystem;
    private GeneticReflexesSystem _geneticReflexesSystem;
    private bool _disposed = false;
    private readonly GomeostasSystem _gomeostas;

    /// <summary>Событие активации триггерного стимула (действия с пульта)</summary>
    public event Action<int, List<int>, bool> TriggerStimulusActivated;

    /// <summary>Событие активации фразового стимула (фразы с пульта)</summary>
    public event Action<int, List<int>, List<int>, int, int, bool> PhraseStimulusActivated;

    #region Инициализация

    private static InfluenceActionSystem _instance;

    /// <summary>
    /// Глобальный экземпляр системы внешних воздействий. Должен быть инициализирован через InitializeInstance().
    /// </summary>
    public static InfluenceActionSystem Instance => _instance ??
      throw new InvalidOperationException("InfluenceAction не инициализирован. Вызовите InitializeInstance() с путями.");

    /// <summary>
    /// Устанавливает систему образов восприятия
    /// </summary>
    public void SetPerceptionImagesSystem(PerceptionImagesSystem perceptionImagesSystem)
    {
      _perceptionImagesSystem = perceptionImagesSystem ?? throw new ArgumentNullException(nameof(perceptionImagesSystem));
    }

    /// <summary>
    /// Устанавливает систему образов действий с пульта
    /// </summary>
    public void SetInfluenceActionsImagesSystem(InfluenceActionsImagesSystem influenceActionsImagesSystem)
    {
      _influenceActionsImagesSystem = influenceActionsImagesSystem ?? throw new ArgumentNullException(nameof(influenceActionsImagesSystem));
    }

    /// <summary>
    /// Устанавливает систему безусловных рефлексов — нужна, чтобы не давать удалить
    /// воздействие, пока оно стоит пусковым триггером рефлекса.
    /// </summary>
    public void SetGeneticReflexesSystem(GeneticReflexesSystem geneticReflexesSystem)
    {
      _geneticReflexesSystem = geneticReflexesSystem ?? throw new ArgumentNullException(nameof(geneticReflexesSystem));
    }

    /// <summary>
    /// Флаг инициализации класса
    /// </summary>
    public static bool IsInitialized => _instance != null;

    /// <summary>
    /// Инициализирует глобальный экземпляр системы внешних воздействий с указанными путями к данным и шаблонам, 
    /// а также ссылкой на систему гомеостаза, на которую действия будут оказывать влияние.
    /// Должен быть вызван один раз при старте приложения, после инициализации GomeostasSystem.
    /// </summary>
    /// <param name="gomeostas">Инициализированный экземпляр GomeostasSystem, управляющий параметрами гомеостаза</param>
    /// <param name="dataFolderPath">Путь к корню каталога <c>Data</c>. Если null — используется путь по умолчанию.</param>
    /// <exception cref="InvalidOperationException">Выбрасывается, если система уже была инициализирована ранее</exception>
    public static void InitializeInstance(
        GomeostasSystem gomeostas,
        string dataFolderPath = null)
    {
      if (_instance != null)
        throw new InvalidOperationException("InfluenceActionSystem уже инициализирован.");

      _instance = new InfluenceActionSystem(gomeostas, dataFolderPath);
    }

    /// <summary>Имя подкаталога данных действий внутри <c>Data</c>.</summary>
    public const string ActionsSubfolder = IsidaDataPaths.ActionsSubfolder;

    private InfluenceActionSystem(
        GomeostasSystem gomeostas,
        string dataFolderPath = null)
    {
      _gomeostas = gomeostas ?? throw new ArgumentNullException(nameof(gomeostas));

      _influenceActionsFolderPath = IsidaDataPaths.ResolveActionsFolder(dataFolderPath);
      try
      {
        EnsureDataDirectory();
        LoadInfluenceActions();
      }
      catch (Exception ex)
      {
        FileValidator.LogError($"InfluenceActionSystem: Ошибка инициализации AdaptiveActionsSystem: {ex.Message}");
        throw;
      }
    }

    #endregion

    #region Константы и структуры

    private const string InfluenceActionsFileName = "InfluenceActions";
    private readonly string _influenceActionsFolderPath;

    private string GetInfluenceActionsFilePath() =>
      Path.Combine(_influenceActionsFolderPath, $"{InfluenceActionsFileName}.dat");

    /// <summary>
    /// Представляет внешнее гомеостатическое воздействие на симбионта
    /// </summary>
    public class GomeostasisInfluenceAction
    {
      /// <summary>
      /// Уникальный идентификатор действия
      /// </summary>
      public int Id { get; set; }

      /// <summary>
      /// Наименование воздействия
      /// </summary>
      public string Name { get; set; }

      /// <summary>
      /// Подробное описание воздействия
      /// </summary>
      public string Description { get; set; }

      private Dictionary<int, int> _influences = new Dictionary<int, int>();
      /// <summary>
      /// Влияние возддействия на параметры гомеостаза (положительное или отрицательное)
      /// </summary>
      /// <remarks>
      /// Ключ — ID параметра, значение — величина воздействия (−10…+10).
      /// Для метрик среды (непустой <see cref="ProbeKey"/>) при сохранении |значение| должно быть
      /// больше <see cref="Gomeostas.GomeostasSystem.DifSensorPar"/>, иначе движок не зафиксирует
      /// значимый «удар» и временное состояние Плохо/Хорошо.
      /// </remarks>
      public Dictionary<int, int> Influences
      {
        get => _influences;
        set
        {
          if (value == null)
          {
            _influences = new Dictionary<int, int>();
            return;
          }

          foreach (var kvp in value)
          {
            var validation = SettingsValidator.ValidateInfluencesParametr(kvp.Value);
            if (!validation.isValid)
              throw new ArgumentOutOfRangeException(nameof(value), validation.errorMessage);
          }
          _influences = new Dictionary<int, int>(value);
        }
      }

      /// <summary>
      /// Список ID воздействий-антагонистов, которые несовместимы с данным воздействием
      /// </summary>
      public List<int> AntagonistInfluences { get; set; } = new List<int>();

      /// <summary>
      /// Ключ пробы метрики среды из <c>metric-probes.json</c>; пусто — воздействие оператора с пульта.
      /// </summary>
      public string ProbeKey { get; set; } = string.Empty;

      /// <summary>true, если воздействие привязано к метрике среды (непустой ProbeKey в InfluenceActions.dat).</summary>
      public bool IsEnvironmentProbeAction =>
          !string.IsNullOrWhiteSpace(ProbeKey);

      /// <summary>
      /// Активна ли метрика среды (опрос probe и давление на виталы). Для операторских EA всегда true.
      /// </summary>
      public bool IsActive { get; set; } = true;
    }

    #endregion

    #region Поля и свойства

    private readonly Dictionary<int, GomeostasisInfluenceAction> _influenceActions = new Dictionary<int, GomeostasisInfluenceAction>();
    private readonly List<GomeostasisInfluenceAction> _influenceActiveActions = new List<GomeostasisInfluenceAction>();
    private int _lastGomeoActionId = 0;

    /// <summary>
    /// Событие удаления гомеостатического воздействия
    /// </summary>
    public event Action<int> InfluenceActionDeleted;

    #endregion

    #region Управление гомеостатическими воздействиями

    /// <summary>
    /// Добавляет новое гомеостатическое воздействие
    /// </summary>
    /// <param name="name">Наименование воздействия</param>
    /// <param name="description">Описание воздействия</param>
    /// <param name="influences">Словарь влияний на параметры гомеостаза (ID параметра -> величина воздействия). Отражает полезный/вредный эффект воздействия.</param>
    /// <param name="antagonistInfluence">Список ID антагонистических действий, которые несовместимы с данным действием</param>
    /// <param name="strictValidation">Флаг строгой проверки параметров. При значении true — выбрасывает исключение при выходе значений за допустимые пределы (-10..+10)</param>
    /// <returns>ID созданного воздействия и массив предупреждений (если были скорректированы значения)</returns>
    /// <exception cref="ArgumentException">Выбрасывается при пустом или null имени воздействия</exception>
    /// <exception cref="ArgumentOutOfRangeException">Выбрасывается при строгой проверке и недопустимых значениях в влияниях (вне диапазона -10..+10)</exception>    
    public (int ActionId, string[] Warnings) AddInfluenceAction(
        string name,
        string description,
        Dictionary<int, int> influences,
        List<int> antagonistInfluence = null,
        bool strictValidation = false)
    {
      if (AppGlobalState.EvolutionStage > 0)
        throw new InvalidOperationException("Работа с гомеостатическими воздействиями разрешена только в стадии 0");

      if (string.IsNullOrWhiteSpace(name))
        throw new ArgumentException("Наименование воздействия не может быть пустым", nameof(name));

      var warnings = new List<string>();

      // Проверка влияний
      if (influences != null)
      {
        foreach (var influence in influences)
        {
          if (influence.Value < -10 || influence.Value > 10)
          {
            string message = $"Влияние на параметр {influence.Key} скорректировано с {influence.Value} до " +
                            $"{ClampInt(influence.Value, -10, 10)} " +
                            "(допустимый диапазон: -10..+10)";
            if (strictValidation)
              throw new ArgumentOutOfRangeException(nameof(influences), influence.Value, message);
            warnings.Add(message);
          }
        }
      }

      _lock.EnterWriteLock();
      try
      {
        int newId = ++_lastGomeoActionId;
        var action = new GomeostasisInfluenceAction
        {
          Id = newId,
          Name = name,
          Description = description,
          Influences = influences?.ToDictionary(kvp => kvp.Key, kvp => ClampInt(kvp.Value, -10, 10)) ?? new Dictionary<int, int>(),
          AntagonistInfluences = antagonistInfluence?.Where(id => id > 0).Distinct().ToList() ?? new List<int>()
        };
        _influenceActions.Add(newId, action);

        return (newId, warnings.ToArray());
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    /// <summary>
    /// Обновляет существующее гомеостатическое воздействие
    /// </summary>
    /// <param name="action">Обновляемое воздействие</param>
    /// <param name="strictValidation">Флаг строгой проверки параметров</param>
    /// <returns>Предупреждения (если есть)</returns>
    /// <exception cref="ArgumentNullException">Выбрасывается при null воздействие</exception>
    /// <exception cref="KeyNotFoundException">Выбрасывается если воздействие не найдено</exception>
    /// <exception cref="ArgumentOutOfRangeException">Выбрасывается при строгой проверке и недопустимых значениях</exception>
    public string[] UpdateAction(GomeostasisInfluenceAction action, bool strictValidation = false)
    {
      if (AppGlobalState.EvolutionStage > 0)
        throw new InvalidOperationException("Работа с гомкостатическими возействиями разрешена только в стадии 0");

      if (action == null)
        throw new ArgumentNullException(nameof(action));

      var warnings = new List<string>();

      // Проверка влияний
      foreach (var influence in action.Influences)
      {
        if (influence.Value < -10 || influence.Value > 10)
        {
          string message = $"Влияние на параметр {influence.Key} скорректировано с {influence.Value} до " +
                          $"{ClampInt(influence.Value, -10, 10)} " +
                          "(допустимый диапазон: -10..+10)";
          if (strictValidation)
            throw new ArgumentOutOfRangeException(nameof(action.Influences), influence.Value, message);
          warnings.Add(message);
          action.Influences[influence.Key] = ClampInt(influence.Value, -10, 10);
        }
      }

      _lock.EnterWriteLock();
      try
      {
        if (!_influenceActions.ContainsKey(action.Id))
          throw new KeyNotFoundException($"Гомеостатическое воздействие с ID {action.Id} не найдено");

        _influenceActions[action.Id] = action;
        return warnings.ToArray();
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    /// <summary>
    /// Удаляет гомеостатическое воздействие по указанному ID.
    /// Следы воздействия в образах (восприятия и образах действий) вычищаются каскадно,
    /// а не блокируют удаление; блокируется только связь отзеркаливания в моторных действиях.
    /// </summary>
    /// <param name="actionId">ID удаляемого воздействия</param>
    /// <returns>True, если воздействие было успешно удалено, иначе False</returns>
    public bool RemoveAction(int actionId)
    {
      _lock.EnterWriteLock();
      try
      {
        if (AppGlobalState.EvolutionStage > 0)
          throw new InvalidOperationException("Работа с гомеостатическими воздействиями разрешена только в стадии 0");

        if (!_influenceActions.ContainsKey(actionId))
          return false;

        if (AdaptiveActionsSystem.IsInitialized &&
            AdaptiveActionsSystem.Instance.IsInfluenceActionIdUsedForMirroring(actionId))
        {
          var actionName = _influenceActions[actionId].Name;
          throw new InvalidOperationException($"Воздействие '{actionName}' (ID: {actionId}) используется для отзеркаливания в действиях симбионта и не может быть удалено");
        }

        // Блокируем удаление, если воздействие стоит триггером в безусловном рефлексе.
        if (_geneticReflexesSystem != null &&
            _geneticReflexesSystem.IsInfluenceActionIdUsedAsTrigger(actionId))
        {
          var actionName = _influenceActions[actionId].Name;
          throw new InvalidOperationException($"Воздействие '{actionName}' (ID: {actionId}) используется как пусковой триггер в безусловных рефлексах и не может быть удалено");
        }

        bool removed = _influenceActions.Remove(actionId);

        _influenceActiveActions.RemoveAll(a => a.Id == actionId);

        foreach (var action in _influenceActions.Values)
        {
          if (action.AntagonistInfluences.Contains(actionId))
          {
            action.AntagonistInfluences.Remove(actionId);
          }
        }

        // Каскад: вычищаем ID из образов, иначе валидация при сохранении не даст записать файлы.
        CascadeRemoveFromImages(actionId);

        InfluenceActionDeleted?.Invoke(actionId);

        return removed;
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    /// <summary>
    /// Каскадно удаляет ID воздействия из образов восприятия и образов действий,
    /// а также сбрасывает зависящие от них пусковые образы стимулов.
    /// </summary>
    /// <param name="actionId">ID удалённого воздействия</param>
    private void CascadeRemoveFromImages(int actionId)
    {
      int perceptionChanged = 0;
      if (_perceptionImagesSystem != null && PerceptionImagesSystem.IsInitialized)
      {
        perceptionChanged = _perceptionImagesSystem.RemoveInfluenceActionFromAllImages(actionId);
        if (perceptionChanged > 0 &&
            !(_perceptionImagesSystem.SavePerceptionImages().Success))
          Logger.Warning($"RemoveAction: не удалось сохранить образы восприятия после очистки ID {actionId}");
      }

      int actionsImagesChanged = 0;
      if (_influenceActionsImagesSystem != null && InfluenceActionsImagesSystem.IsInitialized)
      {
        actionsImagesChanged = _influenceActionsImagesSystem.RemoveInfluenceActionFromAllImages(actionId);
        if (actionsImagesChanged > 0 &&
            !(_influenceActionsImagesSystem.SaveInfluenceActionsImages().Success))
          Logger.Warning($"RemoveAction: не удалось сохранить образы действий после очистки ID {actionId}");
      }

      // Изменённые образы больше не равны прежним пусковым стимулам — сбрасываем кэши,
      // чтобы на следующем предъявлении образ был пересоздан по актуальному составу.
      if (perceptionChanged > 0)
      {
        ActiveCurTriggerStimulusID = 0;
        ActiveCurReflexTriggerStimulusID = 0;
      }
    }

    /// <summary>
    /// Удаляет все активные акции действий с пульта
    /// </summary>
    internal void ClearActiveAction()
    {
      foreach (var action in _influenceActions.Values)
      {
        _influenceActiveActions.RemoveAll(a => a.Id == action.Id);
      }
    }

    /// <summary>
    /// Текущий ID полного образа сочетаний пусковых стимулов: действие + фраза + цвет
    /// Используется как стимул у-рефлексов и автоматизмов
     /// </summary>
    internal int ActiveCurTriggerStimulusID = 0;

    /// <summary>Код зрительного канала, применённый в последнем <see cref="ApplyMultipleInfluenceActions"/>.</summary>
    public int LastAppliedVisualColorId { get; private set; }

    /// <summary>Паттерны команды, применённые в последнем <see cref="ApplyMultipleInfluenceActions"/>.</summary>
    public List<int> LastAppliedCommandPatternIdList { get; private set; } = new List<int>();

    /// <summary>
    /// Узел CAD-фразы (<c>CadOpPhrases</c>), применённый в последнем <see cref="ApplyMultipleInfluenceActions"/>
    /// (PLAN-4 D27, фаза D). Нужен, чтобы CAD-стимул доходил до активации дерева автоматизмов:
    /// образ восприятия сам по себе автоматизм не активирует, <c>cadPhraseId</c> обязан дойти
    /// до <c>PsychicSystem.SensorActivation(..., cadId)</c>. 0 — CAD-стимула не было.
    /// </summary>
    public int LastAppliedCadPhraseId { get; private set; }

    /// <summary>
    /// ID предыдущего CadOps-образа восприятия, применённый в последнем
    /// <see cref="ApplyMultipleInfluenceActions"/> (PLAN-4 D22, живой сдвиг стадии 3).
    /// Нужен, чтобы на «Послать» создать сдвиг «контекст prev-образа → рецепт текущего шага».
    /// 0 — предыдущего образа нет (первый пуш) или стимул не CadOps (дедуп).
    /// </summary>
    public int LastAppliedPrevCadOpImageId { get; private set; }

    /// <summary>
    /// ID образа действий — рецепт текущего шага CadOps-сессии, применённый в последнем
    /// <see cref="ApplyMultipleInfluenceActions"/> (PLAN-4 D22, живой сдвиг стадии 3).
    /// Мотор сдвига: движок не строит рецепт сам (сегментация CAD-сессии — зона хоста).
    /// 0 — рецепт не передан.
    /// </summary>
    public int LastAppliedCadStepRecipeImageId { get; private set; }

    /// <summary>
    /// Монотонная последовательность применённых стимулов: увеличивается на каждый
    /// <see cref="ApplyMultipleInfluenceActions"/>. Нужна, чтобы отличать повторную
    /// активацию того же стимула от нового стимула в том же пульсе (случай 125 / E187):
    /// гейт «один фразовый стимул на пульс» отбрасывал CAD-стимул нажатия «Послать»,
    /// если в том же пульсе уже прошёл командный стимул idle-флушера.
    /// </summary>
    public int LastAppliedStimulusSequence { get; private set; }

    /// <summary>Счётчик последовательности стимулов (см. <see cref="LastAppliedStimulusSequence"/>).</summary>
    private int _appliedStimulusSequence;

    /// <summary>
    /// Текущий ID частичного образа сочетаний пусковых стимулов: только действия.
    /// Используется как стимул б/у рефлексов
    /// </summary>
    internal int ActiveCurReflexTriggerStimulusID = 0;

    /// <summary>
    /// Применяет множественные воздействия с пульта, создаёт образ восприятия и обновляет пару значимости стимула для эпизодической памяти
    /// (сдвиг выполняется после фактического применения, кроме режима наблюдения).
    /// </summary>
    /// <param name="actionIdList">ID гомеостатических воздействий; пустой список — стимул без кнопок гомеостаза (значимость этого тика — 0).</param>
    /// <param name="phraseIdList">ID фраз стимула для образа восприятия.</param>
    /// <param name="commandPatternIdList">ID паттернов команды стимула для образа восприятия.</param>
    /// <param name="authoritativeMode">Режим передачи в событие фразового стимула.</param>
    /// <param name="toneId">ID тона сообщения.</param>
    /// <param name="moodId">ID настроения.</param>
    /// <param name="visualColorId">Код зрительного канала сцены.</param>
    /// <param name="emergencyOverride">Аварийное переопределение (§6.2 EmergencyOverride).</param>
    /// <param name="cadPhraseId">
    /// Узел CAD-фразы (<c>CadOpPhrases</c>) для активации дерева автоматизмов (PLAN-4 D27, фаза D);
    /// 0 — CAD-стимула нет. В образ восприятия <b>не</b> попадает: CAD-ID живёт в отдельном поле
    /// <c>CadPhraseId</c> (D21), а <c>phraseIdList</c> остаётся чисто вербальным.
    /// </param>
    /// <param name="prevCadOpImageId">
    /// ID предыдущего CadOps-образа восприятия для живого сдвига стадии 3 (PLAN-4 D22);
    /// 0 — предыдущего образа нет или стимул не CadOps (в т.ч. дедуп).
    /// </param>
    /// <param name="cadStepRecipeImageId">
    /// ID образа действий — рецепт текущего шага CadOps-сессии для живого сдвига (PLAN-4 D22);
    /// 0 — рецепт не передан.
    /// </param>
    /// <returns>Признак успеха и текст сообщения об ошибках при частичном применении.</returns>
    public (bool Success, string ErrorMessage) ApplyMultipleInfluenceActions(
        List<int> actionIdList,
        List<int> phraseIdList,
        List<int> commandPatternIdList = null,
        bool authoritativeMode = false,
        int toneId = 0,
        int moodId = 0,
        int visualColorId = 0,
        bool emergencyOverride = false,
        int cadPhraseId = 0,
        int prevCadOpImageId = 0,
        int cadStepRecipeImageId = 0)
    {
      string errorMessage = string.Empty;

      if (!GlobalTimer.IsPulsationRunning)
        return (false, "Пульсация выключена — воздействия не применяются");

      // Безопасная проверка состояния симбионта
      if (!_gomeostas.TryEnsureAgentState(AgentCheck.NotDead | AgentCheck.IsActive, silent: true))
        return (false, "Симбионт неактивен или мертв - воздействие невозможно");

      _lock.EnterWriteLock();
      try
      {
        _influenceActiveActions.Clear();
        var errors = new List<string>();

        // собираем все воздействия
        var actionsToApply = new List<GomeostasisInfluenceAction>();
        foreach (var actionId in actionIdList ?? new List<int>())
        {
          if (_influenceActions.TryGetValue(actionId, out var action))
            actionsToApply.Add(action);
          else
            errors.Add($"Воздействие с ID {actionId} не найдено");
        }

        // Заполняем активные воздействия ДО их применения
        _influenceActiveActions.AddRange(actionsToApply);
        if (!AgentVisualColor.IsValidCode(visualColorId))
          visualColorId = AgentVisualColor.White;
        LastAppliedVisualColorId = visualColorId;
        LastAppliedCommandPatternIdList = commandPatternIdList?.ToList() ?? new List<int>();
        LastAppliedCadPhraseId = cadPhraseId;
        LastAppliedPrevCadOpImageId = prevCadOpImageId;
        LastAppliedCadStepRecipeImageId = cadStepRecipeImageId;
        // Новый стимул — новая последовательность: потребители (ReflexesActivator) отличают
        // его от повторной активации того же стимула в том же пульсе (случай 125 / E187).
        _appliedStimulusSequence++;
        LastAppliedStimulusSequence = _appliedStimulusSequence;
        var operatorStimulusIds = FilterOperatorStimulusActionIds(actionIdList);
        ActiveCurTriggerStimulusID = CreatePerceptionImage(
            operatorStimulusIds,
            phraseIdList ?? new List<int>(),
            commandPatternIdList ?? new List<int>(),
            visualColorId);
        // для б/у рефлексов: EA + Command (порядок Command важен); фразу не включаем.
        // Цвет — тот же visualColorId, что и у CS-триггера. Теперь б/у-рефлекс несёт собственный
        // код зрительного канала (GeneticReflex.VisualColorId), и при привязке узла дерева
        // (ReflexTreeSystem.OnGeneticReflexCreated) триггерный образ создаётся тем же цветом.
        // Значит в ReflexTree.dat на уровне ActionID стоит ID цветного образа ровно того типа
        // документа, под который «заточен» рефлекс, и матчинг по ID образа (GetReflexTreeNode →
        // child.ActionID) сходится. Рефлекс с цветом 0 схлопнется в белый образ (как раньше).
        ActiveCurReflexTriggerStimulusID = CreatePerceptionImage(
            operatorStimulusIds,
            new List<int>(),
            commandPatternIdList ?? new List<int>(),
            visualColorId);
        AppGlobalState.LastTriggerStimulusID = ActiveCurTriggerStimulusID;

        // Зрительный канал (цвет сцены) — модальность контекста CS (подмешан в
        // ActiveCurTriggerStimulusID через CreatePerceptionImage), различает «деталь / сборка /
        // чертёж» в образе у-рефлекса. Но цвет НЕ должен превращать в CS нажатие кнопки
        // гомеостаза: кнопка — это US (безусловный рефлекс). Иначе каждый EA-стимул при
        // открытом документе (цвет != белый) зажигал CS-путь и писал CS на том же пульсе, что
        // и US, затирая pending-CS и блокируя association (строгое CS.Pulse < US.Pulse) —
        // из-за чего условные рефлексы перестали создаваться.
        //
        // CAD-стимул (PLAN-4 D27, фаза D): cadPhraseId > 0 — такой же источник «фразевого»
        // пути активации, как вербальная/командная фраза: без этого условия нажатие «Послать»
        // с CAD-токенами не поднимало PhraseStimulusActivated, ReflexesActivator.ActiveFromPhrase
        // не вызывался и SensorActivation(..., cadId) не получал сигнал — распознавание CAD-фразы
        // не влияло на поведение. Рефлексный путь (ActiveFromPhrase) при cadPhraseId > 0
        // корректно обрабатывает пустые списки фраз/команд/действий.
        bool verbalReflexPath = phraseIdList?.Any() == true
            || commandPatternIdList?.Any() == true
            || cadPhraseId > 0
            || (visualColorId != AgentVisualColor.White && actionIdList?.Any() != true);
        if (verbalReflexPath)
          PhraseStimulusActivated?.Invoke(GlobalTimer.GlobalPulsCount, actionIdList, phraseIdList, toneId, moodId, authoritativeMode);
        if (actionIdList?.Any() == true)
          TriggerStimulusActivated?.Invoke(GlobalTimer.GlobalPulsCount, actionIdList, authoritativeMode);

        Dictionary<int, float> homeostasisSnapshotBeforeApply = null;
        bool hasHomeostasisActions = OperatorStimulusHasHomeostasisActionComponents(actionIdList) && actionsToApply.Count > 0;

        if (!AppGlobalState.ObservationMode && hasHomeostasisActions)
          homeostasisSnapshotBeforeApply = SnapshotHomeostasisParameterValues(_gomeostas);

        foreach (var action in actionsToApply)
        {
          var result = ApplySingleInfluenceActionInternal(action);
          if (!result.Success)
            errors.Add($"Воздействие ID {action.Id}: {result.ErrorMessage}");
        }

        if (!AppGlobalState.ObservationMode)
        {
          int newStimulsEffect = homeostasisSnapshotBeforeApply != null
            ? ComputeStimulsEffectFromHomeostasisShift(homeostasisSnapshotBeforeApply, _gomeostas)
            : 0;
          AppGlobalState.AdvanceStimulusEffectPair(newStimulsEffect);
        }

        // Формируем итоговое сообщение
        if (errors.Any())
        {
          errorMessage = $"Частично успешно. Ошибки: {string.Join("; ", errors)}";
          return (true, errorMessage);
        }

        return (true, "Все воздействия успешно применены");
      }
      catch (Exception ex)
      {
        return (false, $"Системная ошибка: {ex.Message}");
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    /// <summary>
    /// Определяет, передан ли с пульта хотя бы один ID гомеостатического воздействия (непустой список).
    /// При пустом списке значимость стимула для эпизодики на этом тике принудительно обнуляется, чтобы не переносить эффект предыдущих кнопок.
    /// </summary>
    /// <param name="actionIdList">Список ID воздействий, как в <see cref="ApplyMultipleInfluenceActions"/>.</param>
    /// <returns>True, если список не null и содержит хотя бы один элемент.</returns>
    public static bool OperatorStimulusHasHomeostasisActionComponents(IReadOnlyCollection<int> actionIdList)
    {
      return actionIdList != null && actionIdList.Count > 0;
    }

    /// <summary>
    /// Снимает значения параметров гомеостаза для последующего сравнения после применения воздействий.
    /// </summary>
    /// <param name="gomeostas">Система гомеостаза.</param>
    /// <returns>Словарь ID параметра — значение.</returns>
    private static Dictionary<int, float> SnapshotHomeostasisParameterValues(GomeostasSystem gomeostas)
    {
      var list = gomeostas.GetAllParameters();
      var snapshot = new Dictionary<int, float>(list.Count);
      for (int i = 0; i < list.Count; i++)
      {
        var p = list[i];
        snapshot[p.Id] = p.Value;
      }
      return snapshot;
    }

    /// <summary>
    /// Суммирует изменения значений параметров гомеостаза между снимком и текущим состоянием, округляет и усечёт к диапазону −10…10.
    /// </summary>
    /// <param name="valuesBeforeApply">Снимок до применения воздействий.</param>
    /// <param name="gomeostas">Система гомеостаза после применения.</param>
    /// <returns>Оценка значимости стимула для записи в пару Prev/Current.</returns>
    private static int ComputeStimulsEffectFromHomeostasisShift(
      Dictionary<int, float> valuesBeforeApply,
      GomeostasSystem gomeostas)
    {
      if (valuesBeforeApply == null || valuesBeforeApply.Count == 0)
        return 0;

      var after = gomeostas.GetAllParameters();
      float sum = 0f;
      for (int i = 0; i < after.Count; i++)
      {
        var p = after[i];
        if (!valuesBeforeApply.TryGetValue(p.Id, out float oldValue))
          oldValue = p.Value;
        sum += p.Value - oldValue;
      }

      int rounded = (int)Math.Round(sum, MidpointRounding.AwayFromZero);
      return ClampInt(rounded, -10, 10);
    }

    /// <summary>
    /// Внутренний метод применения одиночного воздействия (без блокировки).
    /// В режиме наблюдения (AppGlobalState.ObservationMode) эффект на гомеостаз не применяется.
    /// </summary>
    private (bool Success, string ErrorMessage) ApplySingleInfluenceActionInternal(GomeostasisInfluenceAction action)
    {
      try
      {
        if (!_gomeostas.TryEnsureAgentState(AgentCheck.NotDead | AgentCheck.IsActive, silent: true))
          return (false, "Симбионт неактивен или мертв - воздействие невозможно");

        if (AppGlobalState.ObservationMode)
          return (true, string.Empty);

        if (action.IsEnvironmentProbeAction)
          return (true, string.Empty);

        var parameters = _gomeostas.GetAllParameters();
        bool isCriticalImpact = _gomeostas.Calculator.IsExternalImpactCritical(
            action.Influences, parameters);

        foreach (var influence in action.Influences)
        {
          int parameterId = influence.Key;
          int effectValue = influence.Value;

          var param = _gomeostas.GetParameter(parameterId);
          if (param == null)
            return (false, $"Параметр с ID {parameterId} не найден");

          float originalValue = param.Value;
          float newValue = ClampFloat(originalValue + effectValue, 0f, 100f);

          param.Value = newValue;
        }
        _gomeostas.OnExternalInfluenceApplied(isCriticalImpact);

        return (true, string.Empty);
      }
      catch (Exception ex)
      {
        FileValidator.LogError($"{ex.Message}");
        return (false, ex.Message);
      }
    }

    /// <summary>
    /// Создает образ восприятия из примененных воздействий и фраз
    /// </summary>
    private int CreatePerceptionImage(
        List<int> actionIdList,
        List<int> phraseIdList,
        List<int> commandPatternIdList,
        int visualColorId = 0)
    {
      try
      {
        if (_perceptionImagesSystem == null)
          return 0;

        return _perceptionImagesSystem.AddPerceptionImage(
            FilterOperatorStimulusActionIds(actionIdList),
            phraseIdList,
            visualColorId,
            commandPatternIdList);
      }
      catch (Exception ex)
      {
        FileValidator.LogError($"CreatePerceptionImage: Ошибка создания образа восприятия: {ex.Message}");
        return 0;
      }
    }

    /// <summary>
    /// Получает список всех гомеостатических воздействий
    /// </summary>
    /// <returns>ReadOnlyCollection всех воздействий</returns>
    public ReadOnlyCollection<GomeostasisInfluenceAction> GetAllInfluenceActions()
    {
      return new ReadOnlyCollection<GomeostasisInfluenceAction>(_influenceActions.Values.ToList());
    }

    /// <summary>
    /// Возвращает гомеостатическое воздействие по ID (для расшифровки ID в пультовом логе).
    /// </summary>
    /// <param name="actionId">ID воздействия.</param>
    /// <returns>Воздействие или null, если ID отсутствует в справочнике.</returns>
    public GomeostasisInfluenceAction GetInfluenceAction(int actionId)
    {
      _influenceActions.TryGetValue(actionId, out var action);
      return action;
    }

    /// <summary>Воздействия среды: непустой <see cref="GomeostasisInfluenceAction.ProbeKey"/>.</summary>
    public ReadOnlyCollection<GomeostasisInfluenceAction> GetEnvironmentInfluenceActions()
    {
      return new ReadOnlyCollection<GomeostasisInfluenceAction>(
          _influenceActions.Values
              .Where(a => a.IsEnvironmentProbeAction)
              .OrderBy(a => a.Id)
              .ToList());
    }

    /// <summary>Активные метрики среды (опрос и давление разрешены).</summary>
    public ReadOnlyCollection<GomeostasisInfluenceAction> GetActiveEnvironmentInfluenceActions()
    {
      return new ReadOnlyCollection<GomeostasisInfluenceAction>(
          _influenceActions.Values
              .Where(a => a.IsEnvironmentProbeAction && a.IsActive)
              .OrderBy(a => a.Id)
              .ToList());
    }

    /// <summary>
    /// Включает или выключает метрику среды. Сохраняет файл при стадии 0.
    /// </summary>
    public (bool Success, string ErrorMessage) TrySetEnvironmentMetricActive(int actionId, bool isActive)
    {
      if (actionId <= 0)
        return (false, "Некорректный ID метрики.");

      _lock.EnterWriteLock();
      try
      {
        if (!_influenceActions.TryGetValue(actionId, out GomeostasisInfluenceAction action)
            || !action.IsEnvironmentProbeAction)
          return (false, "Метрика среды не найдена.");

        action.IsActive = isActive;
      }
      finally
      {
        _lock.ExitWriteLock();
      }

      if (AppGlobalState.EvolutionStage == 0)
        return SaveInfluenceActions(false);

      return (true, null);
    }

    /// <summary>EA с указанным ProbeKey или null.</summary>
    public GomeostasisInfluenceAction GetInfluenceActionByProbeKey(string probeKey)
    {
      if (string.IsNullOrWhiteSpace(probeKey))
        return null;

      string key = probeKey.Trim();
      return _influenceActions.Values.FirstOrDefault(
          a => string.Equals((a.ProbeKey ?? string.Empty).Trim(), key, StringComparison.Ordinal));
    }

    /// <summary>
    /// Получает список текущих активных гомеостатических воздействий
    /// </summary>
    /// <returns>ReadOnlyCollection активных воздействий</returns>
    public ReadOnlyCollection<GomeostasisInfluenceAction> GetActiveInfluenceActions()
    {
      return new ReadOnlyCollection<GomeostasisInfluenceAction>(_influenceActiveActions.ToList());
    }

    /// <summary>Исключает метрики среды (непустой ProbeKey) — они не входят в образ пускового стимула.</summary>
    public List<int> FilterOperatorStimulusActionIds(IEnumerable<int> actionIds)
    {
      if (actionIds == null)
        return new List<int>();
      var result = new List<int>();
      foreach (int id in actionIds)
      {
        if (id <= 0)
          continue;
        if (_influenceActions.TryGetValue(id, out var action) && action.IsEnvironmentProbeAction)
          continue;
        if (!result.Contains(id))
          result.Add(id);
      }
      return result;
    }

    /// <summary>true, если действие — метрика среды (не операторский стимул).</summary>
    public bool IsEnvironmentProbeActionId(int actionId)
    {
      return actionId > 0
          && _influenceActions.TryGetValue(actionId, out var action)
          && action.IsEnvironmentProbeAction;
    }

    /// <summary>Сумма модулей величин воздействия по параметрам гомеостаза (сравнение «значимости» воздействия).</summary>
    public int GetInfluenceMagnitudeSum(int actionId)
    {
      if (!_influenceActions.TryGetValue(actionId, out var a) || a?.Influences == null || a.Influences.Count == 0)
        return 0;
      int s = 0;
      foreach (var v in a.Influences.Values)
        s += Math.Abs(v);
      return s;
    }

    /// <summary>Сумма со знаком влияний по всем параметрам для одного действия с пульта (оценка намерения оператора).</summary>
    public int GetSignedInfluenceSumForAction(int actionId)
    {
      if (!_influenceActions.TryGetValue(actionId, out var a) || a?.Influences == null || a.Influences.Count == 0)
        return 0;
      int s = 0;
      foreach (var v in a.Influences.Values)
        s += v;
      return s;
    }

    /// <summary>Сумма со знаком по списку действий (несколько кнопок в одном образе).</summary>
    public int GetSignedInfluenceSumForActions(IEnumerable<int> actionIds)
    {
      if (actionIds == null)
        return 0;
      int s = 0;
      foreach (var id in actionIds)
        s += GetSignedInfluenceSumForAction(id);
      return s;
    }

    /// <summary>
    /// Сумма «полезности намерения оператора» по списку воздействий с пульта: для каждого слагаемого effect на параметр
    /// учитывается <see cref="GomeostasSystem.ParameterData.Speed"/> — дефицит-ориентированные (Speed &lt; 0): положительный effect
    /// к значению параметра — улучшение; избыток-ориентированные (Speed &gt; 0) — наоборот.
    /// </summary>
    public int GetSignedOperatorValenceSumForActions(IEnumerable<int> actionIds)
    {
      if (actionIds == null || !GomeostasSystem.IsInitialized)
        return 0;

      int total = 0;
      foreach (var actionId in actionIds)
      {
        if (!_influenceActions.TryGetValue(actionId, out var a) || a?.Influences == null || a.Influences.Count == 0)
          continue;

        foreach (var kvp in a.Influences)
        {
          var param = _gomeostas.GetParameter(kvp.Key);
          if (param == null)
            continue;

          int speed = param.Speed;
          if (speed == 0)
            continue;

          // Дефицит (Speed < 0): +effect → к лучшему; избыток (Speed > 0): +effect → к худшему.
          int orientation = speed < 0 ? 1 : -1;
          total += kvp.Value * orientation;
        }
      }

      return total;
    }

    #endregion

    #region Валидация и коррекция антагонистов

    /// <summary>
    /// Автоматически исправляет асимметричные антагонистические связи для гомеостатических воздействий в переданной коллекции
    /// </summary>
    /// <param name="influences">Коллекция воздействий для исправления</param>
    /// <returns>Количество исправленных связей</returns>
    public int FixInfluenceAntagonistSymmetry(IEnumerable<GomeostasisInfluenceAction> influences)
    {
      int fixesCount = 0;
      var influenceList = influences.ToList();
      var influenceDict = influenceList.ToDictionary(i => i.Id, i => i);

      foreach (var influence in influenceList)
      {
        foreach (var antagonistId in influence.AntagonistInfluences.ToList())
        {
          if (influenceDict.ContainsKey(antagonistId))
          {
            var antagonist = influenceDict[antagonistId];

            if (!antagonist.AntagonistInfluences.Contains(influence.Id))
            {
              antagonist.AntagonistInfluences.Add(influence.Id);
              fixesCount++;
            }
          }
        }
      }

      return fixesCount;
    }

    /// <summary>
    /// Автоматически исправляет асимметричные антагонистические связи для гомеостатических воздействий
    /// </summary>
    /// <returns>Количество исправленных связей</returns>
    public int FixInfluenceAntagonistSymmetry()
    {
      int fixesCount = 0;
      _lock.EnterWriteLock();
      try
      {
        var influences = _influenceActions.Values.ToList();
        fixesCount = FixInfluenceAntagonistSymmetry(influences);

        return fixesCount;
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    /// <summary>
    /// Находит гомеостатические воздействия с асимметричными антагонистическими связями
    /// </summary>
    /// <returns>Список проблемных воздействий</returns>
    public List<GomeostasisInfluenceAction> FindAsymmetricInfluences(IEnumerable<GomeostasisInfluenceAction> influences)
    {
      return FindUnpairedInfluencesForValidation(influences.ToList());
    }

    /// <summary>
    /// Находит воздействия с несимметричными антагонистическими связями для валидации
    /// </summary>
    private List<GomeostasisInfluenceAction> FindUnpairedInfluencesForValidation(List<GomeostasisInfluenceAction> influences)
    {
      var unpaired = new List<GomeostasisInfluenceAction>();
      var influenceDict = influences.ToDictionary(i => i.Id, i => i);

      foreach (var influence in influences)
      {
        if (influence.IsEnvironmentProbeAction)
          continue;

        foreach (var antagonistId in influence.AntagonistInfluences)
        {
          if (influenceDict.ContainsKey(antagonistId))
          {
            var antagonist = influenceDict[antagonistId];
            if (antagonist.IsEnvironmentProbeAction)
              continue;

            if (!antagonist.AntagonistInfluences.Contains(influence.Id))
            {
              if (!unpaired.Contains(influence))
                unpaired.Add(influence);

              break;
            }
          }
        }
      }

      return unpaired;
    }

    #endregion

    #region Работа с файлами

    /// <summary>
    /// Создает каталог параметров действий, если его нет
    /// </summary>
    private void EnsureDataDirectory()
    {
      if (!Directory.Exists(_influenceActionsFolderPath))
      {
        Directory.CreateDirectory(_influenceActionsFolderPath);
      }
    }

    /// <summary>
    /// Загружает гомеостатические воздействия из файла
    /// </summary>
    private void LoadInfluenceActions()
    {
      var path = GetInfluenceActionsFilePath();

      try
      {
        if (FileValidator.IsInfluenceValidActionsFile(path))
        {
          _influenceActions.Clear();
          _lastGomeoActionId = 0;

          foreach (var line in File.ReadLines(path))
          {
            var trimmedLine = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmedLine) || trimmedLine.StartsWith("#"))
              continue;

            var parts = trimmedLine.Split('|');
            if (parts.Length < 4)
            {
              continue;
            }

            if (!int.TryParse(parts[0], out int id))
            {
              continue;
            }

            var action = new GomeostasisInfluenceAction
            {
              Id = id,
              Name = parts[1].Trim(),
              Description = parts[2].Trim(),
              Influences = ParseInfluences(parts[3])
            };

            if (parts.Length >= 5)
            {
              action.AntagonistInfluences = parts[4]
                  .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                  .Where(s => !string.IsNullOrWhiteSpace(s))
                  .Select(s => int.TryParse(s.Trim(), out int aid) ? aid : 0)
                  .Where(aid => aid != 0)
                  .ToList();
            }

            if (parts.Length >= 6)
              action.ProbeKey = parts[5].Trim();

            if (parts.Length >= 7)
              action.IsActive = ParseInfluenceActiveField(parts[6]);

            _influenceActions[action.Id] = action;
            if (action.Id > _lastGomeoActionId)
              _lastGomeoActionId = action.Id;
          }
        }
        else
        {
          EnsureDataDirectory();
          var lines = new List<string>
          {
            FileValidator.FileHeaders.InfluenceActionsFormat,
            FileValidator.FileHeaders.InfluenceActionsBenefit,
            FileValidator.FileHeaders.InfluenceAntagonists,
            FileValidator.FileHeaders.InfluenceActionsProbeKey,
            FileValidator.FileHeaders.InfluenceActionsActive
          };
          File.WriteAllLines(path, lines);
          _influenceActions.Clear();
          _lastGomeoActionId = 0;
        }
      }
      catch
      {
        throw;
      }
    }

    /// <summary>
    /// Сохраняет все гомеостатические воздействия в файл
    /// </summary>
    /// <returns>Кортеж (успех, сообщение об ошибке)</returns>
    public (bool Success, string ErrorMessage) SaveInfluenceActions(bool IsValidate = true)
    {
      if (AppGlobalState.EvolutionStage > 0)
        throw new InvalidOperationException("Работа с гомеостатическими воздействиями разрешена только в стадии 0");
      
      if (IsValidate)
      {
        if (!ValidateAllInfluenceActions(_influenceActions.Values, out string errorMessage))
          return (false, errorMessage);
      }
      EnsureDataDirectory();

      _lock.EnterWriteLock();
      try
      {
          var lines = new List<string>
          {
            FileValidator.FileHeaders.InfluenceActionsFormat,
            FileValidator.FileHeaders.InfluenceActionsBenefit,
            FileValidator.FileHeaders.InfluenceAntagonists,
            FileValidator.FileHeaders.InfluenceActionsProbeKey,
            FileValidator.FileHeaders.InfluenceActionsActive
          };

        foreach (var action in _influenceActions.Values.OrderBy(a => a.Id))
        {
          lines.Add($"{action.Id}|{action.Name}|{action.Description}|" +
                   $"{InfluencesToString(action.Influences)}|" +
                   $"{string.Join(",", action.AntagonistInfluences)}|" +
                   $"{(action.ProbeKey ?? string.Empty).Trim()}|" +
                   $"{FormatInfluenceActiveField(action)}");
        }
        var linCount = 6;
        if (lines.Count == 4)
          linCount = 4; // для случая очистки всего кроме шапки

        var result = FileValidator.SafeSaveFile(
            GetInfluenceActionsFilePath(),
            lines,
            content => FileValidator.IsInfluenceValidActionsFile(string.Join(Environment.NewLine, content)),
            minLinesCount: linCount,
            fileDescription: "гомеостатических воздействий");

        if (!result.Success)
        {
        }

        return result;
      }
      catch (Exception ex)
      {
        return (false, ex.Message);
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    /// <summary>
    /// Выполняет комплексную валидацию всех гомеостатических воздействий.
    /// Проверяет: дубликаты ID, пустые имена, ссылки на несуществующие антагонисты и антагонистические конфликты.
    /// </summary>
    /// <param name="influences">Список гомеостатических воздействий</param>
    /// <param name="errorMessage">Сообщение об ошибке, если валидация не прошла.</param>
    /// <returns>True, если валидация успешна, иначе false.</returns>
    public bool ValidateAllInfluenceActions(IEnumerable<GomeostasisInfluenceAction> influences, out string errorMessage)
    {
      errorMessage = string.Empty;
      try
      {
        var actions = influences.ToList();

        if (!actions.Any())
        {
          errorMessage = "Нет гомеостатических воздействий для валидации.";
          return false;
        }

        var existingIds = actions.Select(a => a.Id).ToHashSet();

        // Проверка: дубликаты ID (уже гарантируется словарём, но на всякий случай)
        if (existingIds.Count != actions.Count)
        {
          errorMessage = "Обнаружены дубликаты ID гомеостатических воздействий.";
          return false;
        }

        // Проверка: пустые или null имена
        var invalidNameAction = actions.FirstOrDefault(a => string.IsNullOrWhiteSpace(a.Name));
        if (invalidNameAction != null)
        {
          errorMessage = $"Гомеостатическое воздействие с ID {invalidNameAction.Id} имеет пустое или null имя.";
          return false;
        }

        // Проверка: антагонисты ссылаются только на существующие ID
        foreach (var action in actions)
        {
          if (!string.IsNullOrWhiteSpace(action.ProbeKey))
          {
            var probeCheck = SettingsValidator.ValidateEnvironmentProbeKey(action.ProbeKey);
            if (!probeCheck.isValid)
            {
              errorMessage = $"Гомеостатическое воздействие с ID {action.Id}: {probeCheck.errorMessage}";
              return false;
            }

            if (action.AntagonistInfluences.Count > 0)
            {
              errorMessage =
                  $"Гомеостатическое воздействие с ID {action.Id}: при заданном ProbeKey антагонисты должны быть пусты.";
              return false;
            }

            float minPressureMagnitude = _gomeostas.DifSensorPar;
            foreach (KeyValuePair<int, int> inf in action.Influences)
            {
              if (inf.Value == 0)
                continue;
              if (Math.Abs(inf.Value) <= minPressureMagnitude)
              {
                errorMessage =
                    $"Гомеостатическое воздействие с ID {action.Id}: величина давления на параметр {inf.Key} " +
                    $"({inf.Value}) должна быть по модулю больше DifSensorPar ({minPressureMagnitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}), " +
                    "чтобы в движке срабатывало временное состояние Плохо/Хорошо.";
                return false;
              }
            }
          }

          var invalidAntagonist = action.AntagonistInfluences
              .FirstOrDefault(aid => !existingIds.Contains(aid));

          if (invalidAntagonist != 0)
          {
            errorMessage = $"Гомеостатическое воздействие с ID {action.Id} ссылается на несуществующий антагонист: {invalidAntagonist}";
            return false;
          }

          foreach (int antagonistId in action.AntagonistInfluences)
          {
            var antagonist = actions.FirstOrDefault(a => a.Id == antagonistId);
            if (antagonist != null && antagonist.IsEnvironmentProbeAction)
            {
              errorMessage =
                  $"Гомеостатическое воздействие с ID {action.Id} не может иметь антагонистом воздействие среды ID {antagonistId}.";
              return false;
            }
          }
        }

        var duplicateProbeKey = actions
            .Where(a => !string.IsNullOrWhiteSpace(a.ProbeKey))
            .GroupBy(a => a.ProbeKey.Trim(), StringComparer.Ordinal)
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicateProbeKey != null)
        {
          errorMessage =
              $"Дублирующийся ProbeKey «{duplicateProbeKey.Key}» у воздействий: " +
              string.Join(", ", duplicateProbeKey.Select(a => a.Id));
          return false;
        }

        // Проверка асимметричных антагонистов
        var unpairedInfluences = FindUnpairedInfluencesForValidation(actions);
        if (unpairedInfluences.Any())
        {
          var unpairedList = string.Join(", ", unpairedInfluences.Select(s => $"{s.Name} (ID:{s.Id})"));
          errorMessage = $"AsymmetricInfluences: Обнаружены несимметричные антагонистические связи:\n{unpairedList}\n\n";
          return false;
        }

        // Проверку в образах делать не надо, потому как эта валидация так же при обновлении используется
        return true;
      }
      catch (Exception ex)
      {
        errorMessage = $"Ошибка при валидации воздействий: {ex.Message}";
        return false;
      }
    }
    /// <summary>
    /// Парсит строку влияний в словарь
    /// </summary>
    private Dictionary<int, int> ParseInfluences(string influenceStr)
    {
      var influences = new Dictionary<int, int>();
      if (string.IsNullOrWhiteSpace(influenceStr)) return influences;

      var pairs = influenceStr.Split(';');
      foreach (var pair in pairs)
      {
        var kv = pair.Split(':');
        if (kv.Length == 2 &&
            int.TryParse(kv[0], out int paramId) &&
            int.TryParse(kv[1], out int effect))
        {
          influences[paramId] = GomeostasSystem.ClampInt(effect, -10, 10);
        }
      }
      return influences;
    }

    /// <summary>
    /// Преобразует словарь влияний в строку
    /// </summary>
    private string InfluencesToString(Dictionary<int, int> influences)
    {
      return string.Join(";", influences.Select(kv => $"{kv.Key}:{kv.Value}"));
    }

    private static bool ParseInfluenceActiveField(string raw)
    {
      if (string.IsNullOrWhiteSpace(raw))
        return true;

      string v = raw.Trim();
      if (string.Equals(v, "false", StringComparison.OrdinalIgnoreCase)
          || string.Equals(v, "0", StringComparison.Ordinal)
          || string.Equals(v, "нет", StringComparison.OrdinalIgnoreCase))
        return false;

      return true;
    }

    private static string FormatInfluenceActiveField(GomeostasisInfluenceAction action)
    {
      if (action == null)
        return "true";
      if (!action.IsEnvironmentProbeAction)
        return action.IsActive ? "true" : "false";
      return action.IsActive ? "true" : "false";
    }

    #endregion

    #region IDisposable

    /// <summary>
    /// Освобождает ресурсы, используемые объектом AdaptiveActionsSystem
    /// </summary>
    public void Dispose()
    {
      if (_disposed) return;
      try
      {
        if (AppGlobalState.EvolutionStage == 0)
          SaveInfluenceActions();
      }
      catch (Exception ex)
      {
        FileValidator.LogError($"Error during disposal: {ex.Message}");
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
