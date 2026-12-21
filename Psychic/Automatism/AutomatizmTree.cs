using ISIDA.Common;
using ISIDA.Psychic.Understanding;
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
  /// Узел дерева автоматизмов
  /// </summary>
  public class AutomatizmNode
  {
    /// <summary>
    /// ID узла
    /// </summary>
    public int ID { get; set; }

    /// <summary>
    /// Базовое состояние: -1 - Плохо, 0 - Норма, 1 - Хорошо. Ноль — рабочий код, не «отсутствует».
    /// </summary>
    public int BaseID { get; set; }

    /// <summary>
    /// ID эмоции
    /// </summary>
    public int EmotionID { get; set; }

    /// <summary>
    /// ID образа сочетания действий с Пульта
    /// </summary>
    public int ActivityID { get; set; }

    /// <summary>
    /// ID образа контекста сообщения: сочетание Tone и Mood. Ноль — допустимый рабочий код (тон/настроение по умолчанию).
    /// </summary>
    public int ToneMoodID { get; set; }

    /// <summary>
    /// ID первого символа фразы
    /// </summary>
    public int SimbolID { get; set; }

    /// <summary>
    /// ID вербального образа
    /// </summary>
    public int VerbID { get; set; }

    /// <summary>
    /// ID образа команды (CommandChannel PhraseTree)
    /// </summary>
    public int CommandID { get; set; }

    /// <summary>
    /// Код зрительного канала сцены (<see cref="AgentVisualColor"/>): 0 — белый (нейтральный), иначе чёрный или спектральный оттенок.
    /// Уточняет контекст после <see cref="CommandID"/>; на родительских шагах ветки — 0.
    /// </summary>
    public int VisualID { get; set; }

    /// <summary>
    /// ID узла CadOp-фразы (CadOpPhrases) — аналог VerbID/CommandID для CAD-канала восприятия.
    /// </summary>
    public int CadPhraseId { get; set; }

    /// <summary>
    /// Дочерние узлы (ветвление)
    /// </summary>
    public List<AutomatizmNode> Children { get; set; } = new List<AutomatizmNode>();

    /// <summary>
    /// ID родителя
    /// </summary>
    public int ParentID { get; set; }

    /// <summary>
    /// Адрес родителя
    /// </summary>
    public AutomatizmNode ParentNode { get; set; }
  }

  /// <summary>
  /// Система дерева автоматизмов. При обходе и построении веток: Состояние (BaseID), Тон/Настроение (ToneMoodID) имеют рабочий код 0 — не трактовать 0 как отсутствие параметра (см. .cursor/rules/isida-tree-zero-valid-params.mdc).
  /// </summary>
  public sealed class AutomatizmTreeSystem : IDisposable
  {
    private readonly ReaderWriterLockSlim _lock = new ReaderWriterLockSlim();
    private bool _disposed = false;
    private readonly string _psychicDataPath;

    #region Инициализация

    private static AutomatizmTreeSystem _instance;

    /// <summary>
    /// Глобальный экземпляр системы дерева автоматизмов
    /// </summary>
    public static AutomatizmTreeSystem Instance => _instance ??
        throw new InvalidOperationException("AutomatizmTreeSystem не инициализирован. Вызовите InitializeInstance().");

    /// <summary>
    /// Флаг инициализации класса
    /// </summary>
    public static bool IsInitialized => _instance != null;

    /// <summary>
    /// Инициализирует глобальный экземпляр системы дерева автоматизмов
    /// </summary>
    public static void InitializeInstance(string dataFolderPath = null)
    {
      if (_instance != null)
        throw new InvalidOperationException("AutomatizmTreeSystem уже инициализирован.");

      _instance = new AutomatizmTreeSystem(dataFolderPath);
    }

    private AutomatizmTreeSystem(string dataFolderPath = null)
    {
      _psychicDataPath = IsidaDataPaths.ResolvePsychicSubmoduleFolder(dataFolderPath, "Automatism");

      try
      {
        EnsureDataDirectory();
        LoadAutomatizmTree();
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
        throw;
      }
    }

    #endregion

    #region Константы и поля

    private const string AutomatizmTreeFileName = "automatizm_tree";

    /// <summary>
    /// Основное дерево автоматизмов
    /// </summary>
    public AutomatizmNode Tree { get; private set; } = new AutomatizmNode { ID = 0 };

    /// <summary>
    /// Узлы дерева по ID (для быстрого доступа)
    /// </summary>
    private readonly Dictionary<int, AutomatizmNode> _nodesById = new Dictionary<int, AutomatizmNode>();

    /// <summary>
    /// Последовательность узлов активной ветки
    /// </summary>
    public List<int> ActiveBranchNodeArr { get; private set; } = new List<int>();

    /// <summary>
    /// ID последнего активного узла при активации дерева
    /// </summary>
    public int DetectedActiveLastNodeId { get; private set; }

    /// <summary>
    /// Нераспознанный остаток - НОВИЗНА
    /// </summary>
    public List<int> CurrentAutomatizmTreeEnd { get; private set; }

    /// <summary>
    /// Текущий шаг при активации
    /// </summary>
    private int _currentStepCount = 0;

    /// <summary>
    /// ID последнего созданного узла
    /// </summary>
    private int _lastAutomatizmNodeId = 0;

    /// <summary>
    /// Запрет на сканирование дерева в это время
    /// </summary>
    private bool _notAllowScanInTreeThisTime = false;

    #endregion

    #region Вторичная инициализация

    /// <summary>
    /// Установить ссылку на дерево проблем. Оставлен для совместимости.
    /// Дерево проблем обновляется через UnderstandingTreeSystem.ActivateSituation в PsychicSystem.
    /// </summary>
    public void SetProblemTree(ProblemTreeSystem problemTree) { }

    #endregion

    #region Управление узлами дерева

    /// <summary>
    /// Создает новый узел дерева автоматизмов.
    /// Не допускает создание узла, когда оба ActivityID и VerbID равны 0 (допускается только для прямых потомков корня — три базовые ветки).
    /// </summary>
    /// <param name="parent">Родительский узел дерева.</param>
    /// <param name="id">ID узла; 0 — назначить следующий свободный.</param>
    /// <param name="baseId">Базовое состояние (-1 / 0 / 1).</param>
    /// <param name="emotionId">ID образа эмоций.</param>
    /// <param name="activityId">ID образа сочетания действий с пульта.</param>
    /// <param name="toneMoodId">ID тона и настроения.</param>
    /// <param name="simbolId">ID первого символа фразы.</param>
    /// <param name="verbID">ID вербального образа.</param>
    /// <param name="commandID">ID образа команды.</param>
    /// <param name="visualID">Код зрительного канала (<see cref="AgentVisualColor"/>); на родительских шагах ветки — 0.</param>
    /// <param name="cadPhraseId">ID узла CadOpPhrases (Cad-канал).</param>
    /// <param name="checkUnicum">Проверять уникальность и отклонять дубликаты.</param>
    public (int Id, AutomatizmNode Node) CreateNewAutomatizmNode(
        AutomatizmNode parent,
        int id,
        int baseId,
        int emotionId,
        int activityId,
        int toneMoodId,
        int simbolId,
        int verbID,
        int commandID,
        int visualID,
        int cadPhraseId,
        bool checkUnicum = true)
    {
      if (parent == null)
        return (0, null);

      if (!AgentVisualColor.IsValidCode(visualID))
        visualID = AgentVisualColor.White;

      // Не допускаем под не-корнем только узлы «только BaseID» (все остальные 0) — иначе разрешаем эмоцию, toneMood и т.д.
      if (checkUnicum && parent.ID != 0
          && emotionId == 0 && activityId == 0 && toneMoodId == 0 && simbolId == 0 && verbID == 0 && commandID == 0 && visualID == 0 && cadPhraseId == 0)
        return (0, null);

      try
      {
        if (checkUnicum)
        {
          var existing = FindAutomatizmTreeNodeFromCondition(baseId, emotionId, activityId, toneMoodId, simbolId, verbID, commandID, visualID, cadPhraseId);
          if (existing.Node != null)
            return existing;
        }

        if (id == 0)
        {
          _lastAutomatizmNodeId++;
          id = _lastAutomatizmNodeId;
        }
        else
        {
          if (_lastAutomatizmNodeId < id)
            _lastAutomatizmNodeId = id;
        }

        var node = new AutomatizmNode
        {
          ID = id,
          ParentNode = parent,
          ParentID = parent.ID,
          BaseID = baseId,
          EmotionID = emotionId,
          ActivityID = activityId,
          ToneMoodID = toneMoodId,
          SimbolID = simbolId,
          VerbID = verbID,
          CommandID = commandID,
          VisualID = visualID,
          CadPhraseId = cadPhraseId
        };

        parent.Children.Add(node);
        _nodesById[id] = node;

        return (id, node);
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
        throw;
      }
    }

    /// <summary>
    /// Находит конечный узел по условиям
    /// </summary>
    /// <param name="baseId">Базовое состояние.</param>
    /// <param name="emotionId">ID образа эмоций.</param>
    /// <param name="activityId">ID образа действий.</param>
    /// <param name="toneMoodId">ID тона и настроения.</param>
    /// <param name="simbolId">ID первого символа фразы.</param>
    /// <param name="verbID">ID вербального образа.</param>
    /// <param name="commandID">ID образа команды.</param>
    /// <param name="visualID">Код зрительного канала; 0 — нейтральный (белый).</param>
    /// <param name="cadPhraseId">ID узла CadOpPhrases; 0 — нет Cad-фразы.</param>
    public (int Id, AutomatizmNode Node) FindAutomatizmTreeNodeFromCondition(
        int baseId,
        int emotionId,
        int activityId,
        int toneMoodId,
        int simbolId,
        int verbID,
        int commandID,
        int visualID,
        int cadPhraseId)
    {
      if (!AgentVisualColor.IsValidCode(visualID))
        visualID = AgentVisualColor.White;

      _lock.EnterReadLock();
      try
      {
        foreach (var child in Tree.Children)
        {
          var result = CheckAutomatizmTree(child, baseId, emotionId, activityId, toneMoodId, simbolId, verbID, commandID, visualID, cadPhraseId);
          if (result.Node != null)
            return result;
        }
        return (0, null);
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Находит конечный узел по полному вектору условий или создаёт его вместе с цепочкой родителей.
    /// </summary>
    /// <param name="baseId">Базовое состояние (-1 / 0 / 1).</param>
    /// <param name="emotionId">ID образа эмоций.</param>
    /// <param name="activityId">ID образа действий.</param>
    /// <param name="toneMoodId">ID тона и настроения.</param>
    /// <param name="simbolId">ID первого символа фразы.</param>
    /// <param name="verbID">ID вербального образа.</param>
    /// <param name="commandID">ID образа команды.</param>
    /// <param name="visualID">Код зрительного канала (<see cref="AgentVisualColor"/>).</param>
    /// <param name="cadPhraseId">ID узла CadOpPhrases (Cad-канал).</param>
    /// <returns>ID найденного или созданного узла; 0 — узел не создан.</returns>
    /// <remarks>
    /// Родительский путь строится по уровням иерархии (база → эмоция → activity → toneMood →
    /// simbol → verb → command → visual → cad): на каждом уровне обнуляется старший ненулевой
    /// уровень условий. Промежуточные узлы создаются рекурсивно; корнем служит базовая ветка
    /// (<c>BaseID</c> ∈ {-1, 0, 1} при остальных нулевых условиях).
    /// </remarks>
    public int FindOrCreateNodeByCondition(
        int baseId,
        int emotionId,
        int activityId,
        int toneMoodId,
        int simbolId,
        int verbID,
        int commandID,
        int visualID,
        int cadPhraseId)
    {
      var existing = FindAutomatizmTreeNodeFromCondition(
          baseId, emotionId, activityId, toneMoodId, simbolId, verbID, commandID, visualID, cadPhraseId);
      if (existing.Node != null)
        return existing.Id;

      AutomatizmNode parentNode = GetParentNodeForCondition(
          baseId, emotionId, activityId, toneMoodId, simbolId, verbID, commandID, visualID, cadPhraseId);
      if (parentNode == null)
        return 0;

      var (newNodeId, _) = CreateNewAutomatizmNode(
          parentNode,
          0,
          baseId,
          emotionId,
          activityId,
          toneMoodId,
          simbolId,
          verbID,
          commandID,
          visualID,
          cadPhraseId,
          true);

      return newNodeId;
    }

    /// <summary>
    /// Возвращает родительский узел для заданных условий: на один уровень иерархии выше.
    /// При необходимости рекурсивно создаёт промежуточные узлы.
    /// </summary>
    /// <param name="baseId">Базовое состояние.</param>
    /// <param name="emotionId">ID образа эмоций.</param>
    /// <param name="activityId">ID образа действий.</param>
    /// <param name="toneMoodId">ID тона и настроения.</param>
    /// <param name="simbolId">ID первого символа фразы.</param>
    /// <param name="verbID">ID вербального образа.</param>
    /// <param name="commandID">ID образа команды.</param>
    /// <param name="visualID">Код зрительного канала.</param>
    /// <param name="cadPhraseId">ID узла CadOpPhrases.</param>
    /// <returns>Родительский узел; <c>null</c> — базовая ветка не найдена.</returns>
    private AutomatizmNode GetParentNodeForCondition(
        int baseId,
        int emotionId,
        int activityId,
        int toneMoodId,
        int simbolId,
        int verbID,
        int commandID,
        int visualID,
        int cadPhraseId)
    {
      var (pBase, pEmo, pAct, pTone, pSim, pVerb, pCommand, pVis, pCad) = GetParentCondition(
          baseId, emotionId, activityId, toneMoodId, simbolId, verbID, commandID, visualID, cadPhraseId);

      // Родитель — базовая ветка (прямой потомок корня)
      if (IsBaseBranchNode(pBase, pEmo, pAct, pTone, pSim, pVerb, pCommand, pVis, pCad))
      {
        foreach (var child in Tree.Children)
        {
          if (child.BaseID == pBase)
            return child;
        }

        Logger.Error($"Не найден корневой узел с baseId={pBase}");
        return null;
      }

      // Родитель — промежуточный узел; находим или создаём его
      int parentId = FindOrCreateNodeByCondition(pBase, pEmo, pAct, pTone, pSim, pVerb, pCommand, pVis, pCad);
      if (parentId <= 0)
        return null;

      return GetNodeById(parentId);
    }

    /// <summary>
    /// Есть ли в дереве узел с указанным <c>CadPhraseId</c> (кросс-канальная защита PLAN-4 D27).
    /// Обход по индексу <see cref="_nodesById"/> — O(1) по числу узлов, без рекурсии по веткам.
    /// </summary>
    /// <param name="cadPhraseId">Искомый ID узла CadOpPhrases; 0 — «не задано», поиск не выполняется.</param>
    /// <returns>True если узел с таким CadPhraseId существует.</returns>
    private bool HasCadPhraseInBranch(int cadPhraseId)
    {
      if (cadPhraseId <= 0)
        return false;

      _lock.EnterReadLock();
      try
      {
        return _nodesById.Values.Any(n => n != null && n.CadPhraseId == cadPhraseId);
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Рекурсивно проверяет дерево на соответствие условиям
    /// </summary>
    private (int Id, AutomatizmNode Node) CheckAutomatizmTree(
        AutomatizmNode node,
        int baseId,
        int emotionId,
        int activityId,
        int toneMoodId,
        int simbolId,
        int verbID,
        int commandID,
        int visualID,
        int cadPhraseId)
    {
      if (node.BaseID == baseId && node.EmotionID == emotionId &&
          node.ActivityID == activityId && toneMoodId == node.ToneMoodID &&
          node.SimbolID == simbolId && node.VerbID == verbID && node.CommandID == commandID && node.VisualID == visualID && node.CadPhraseId == cadPhraseId)
      {
        return (node.ID, node);
      }

      if (node.Children == null || node.Children.Count == 0)
        return (0, null);

      foreach (var child in node.Children)
      {
        var result = CheckAutomatizmTree(child, baseId, emotionId, activityId, toneMoodId, simbolId, verbID, commandID, visualID, cadPhraseId);
        if (result.Node != null)
          return result;
      }

      return (0, null);
    }

    /// <summary>
    /// Создает первые три ветки базовых состояний
    /// </summary>
    public void CreateBasicAutomatizmTree()
    {
      _notAllowScanInTreeThisTime = true;

      try
      {
        CreateNewAutomatizmNode(Tree, 0, -1, 0, 0, 0, 0, 0, 0, 0, 0, false);
        CreateNewAutomatizmNode(Tree, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false);
        CreateNewAutomatizmNode(Tree, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, false);
      }
      finally
      {
        _notAllowScanInTreeThisTime = false;
      }
    }

    /// <summary>
    /// Получает узел по ID
    /// </summary>
    public AutomatizmNode GetNodeById(int id)
    {
      _lock.EnterReadLock();
      try
      {
        return _nodesById.TryGetValue(id, out var node) ? node : null;
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Обновляет CadPhraseId узла (для привязки CadOp-фразы к узлу дерева).
    /// </summary>
    public bool SetNodeCadPhraseId(int nodeId, int cadPhraseId)
    {
      _lock.EnterWriteLock();
      try
      {
        var node = GetNodeById(nodeId);
        if (node == null)
          return false;
        node.CadPhraseId = cadPhraseId;
        return true;
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    /// <summary>
    /// Обновляет VerbID узла (для склейки вербального триггера: «ма ма» → «мама» без создания нового узла).
    /// </summary>
    public bool SetNodeVerbID(int nodeId, int verbId)
    {
      if (nodeId <= 0) return false;
      _lock.EnterWriteLock();
      try
      {
        if (!_nodesById.TryGetValue(nodeId, out var node)) return false;
        node.VerbID = verbId;
        return true;
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    /// <summary>
    /// Полностью очищает дерево автоматизмов, сбрасывая все данные
    /// </summary>
    /// <returns>True если очистка выполнена успешно</returns>
    internal bool ClearTree()
    {
      _lock.EnterWriteLock();
      try
      {
        Tree = new AutomatizmNode { ID = 0 };
        _nodesById.Clear();
        _nodesById[0] = Tree;

        _lastAutomatizmNodeId = 0;
        DetectedActiveLastNodeId = 0;
        ActiveBranchNodeArr.Clear();
        CurrentAutomatizmTreeEnd = null;
        _currentStepCount = 0;
        _notAllowScanInTreeThisTime = false;

        CreateBasicAutomatizmTree();

        return true;
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
        return false;
      }
      finally
      {
        _lock.ExitWriteLock();
      }
    }

    #endregion

    #region Активация дерева

    /// <summary>
    /// Инициализирует структуры дерева
    /// </summary>
    private void InitializeTree()
    {
      Tree = new AutomatizmNode { ID = 0 };
      _nodesById.Clear();
      _nodesById[0] = Tree;
      _lastAutomatizmNodeId = 0;
    }

    /// <summary>
    /// Активация дерева автоматизмов
    /// </summary>
    /// <param name="baseId">Базовое состояние.</param>
    /// <param name="emotionId">ID образа эмоций.</param>
    /// <param name="activityId">ID образа действий.</param>
    /// <param name="toneMoodId">ID тона и настроения.</param>
    /// <param name="simbolId">ID первого символа фразы.</param>
    /// <param name="verbID">ID вербального образа.</param>
    /// <param name="commandID">ID образа команды.</param>
    /// <param name="visualID">Код зрительного канала сцены (<see cref="AgentVisualColor"/>).</param>
    /// <param name="cadPhraseId">ID узла CAD-фразы (<c>CadOpPhrases</c>, PLAN-4 D27); 0 — CAD-стимула нет.</param>
    /// <param name="isUnrecognizedPhrase">Флаг нераспознанной фразы при обходе дерева.</param>
    public int AutomatizmTreeActivation(
        int baseId,
        int emotionId,
        int activityId,
        int toneMoodId,
        int simbolId,
        int verbID,
        int commandID = 0,
        int visualID = 0,
        int cadPhraseId = 0,
        bool isUnrecognizedPhrase = false)
    {
      if (_notAllowScanInTreeThisTime || AppGlobalState.EvolutionStage < 2)
      {
        if (cadPhraseId > 0)
          Logger.Info($"AutomatizmTreeActivation(CAD): отказ на входе — scanBlocked={_notAllowScanInTreeThisTime}, " +
              $"стадия={AppGlobalState.EvolutionStage}, cadPhraseId={cadPhraseId}");
        return 0;
      }

      if (!AgentVisualColor.IsValidCode(visualID))
        visualID = AgentVisualColor.White;

      _notAllowScanInTreeThisTime = true;

      try
      {
        DetectedActiveLastNodeId = 0;
        ActiveBranchNodeArr.Clear();
        CurrentAutomatizmTreeEnd = null;
        _currentStepCount = 0;
        AppGlobalState.CurrentFindAtmzStepCount = _currentStepCount;

        var condArr = GetActiveConditionsArr(baseId, emotionId, activityId, toneMoodId, simbolId, verbID, commandID, visualID, cadPhraseId);

        // Кросс-канальная защита (PLAN-4 D27): CAD-стимул (cadPhraseId > 0) матчит только узлы
        // с точным CadPhraseId > 0. Узел с CadPhraseId == 0 — «условие не задано» (wildcard) для
        // вербальных стимулов, но CAD-стимул его игнорирует: иначе любой CAD-шаг попадал бы в
        // вербальную ветку с совпадающим BaseID. В обратную сторону защита не нужна: у вербального
        // стимула cadPhraseId == 0, и на уровне 8 он совпадёт только с узлами CadPhraseId == 0.
        if (cadPhraseId > 0 && !HasCadPhraseInBranch(cadPhraseId))
        {
          Logger.Info($"AutomatizmTreeActivation(CAD): в дереве нет узла с CadPhraseId={cadPhraseId} — " +
              $"активация отменена; CadPhraseId в дереве: [{DescribeCadPhraseIdsInTree()}]");
          return 0;
        }

        if (cadPhraseId > 0)
          Logger.Info($"AutomatizmTreeActivation(CAD): старт поиска cadPhraseId={cadPhraseId}, " +
              $"условия=[base={baseId}, emo={emotionId}, act={activityId}, toneMood={toneMoodId}, " +
              $"simbol={simbolId}, verb={verbID}, cmd={commandID}, visual={visualID}]");

        foreach (var node in Tree.Children)
        {
          if (condArr[0] == node.BaseID)
          {
            DetectedActiveLastNodeId = node.ID;
            var remaining = condArr.Skip(1).ToList();
            ConditionAutomatizmFound(1, remaining, node, cadPhraseId > 0);
            break;
          }
        }

        if (DetectedActiveLastNodeId > 0)
        {
          CurrentAutomatizmTreeEnd = condArr.Skip(_currentStepCount).ToList();

          // Строим ветку до листа с полным набором условий (baseId..visualID), чтобы узел был пусковым для автоматизма.
          // Раньше использовалось _currentStepCount < GetConditionsCount(condArr): при verbID!=0 и нулях в середине
          // (например [0,1,0,200,17,333]) получалось 5 < 4 → ветка не строилась, возвращался узел без VerbID/ActivityID.
          if (_currentStepCount < condArr.Count)
            DetectedActiveLastNodeId = FormingBranch(DetectedActiveLastNodeId, _currentStepCount, condArr);
        }
        else
        {
          DetectedActiveLastNodeId = FormingBranch(0, _currentStepCount, condArr);
          CurrentAutomatizmTreeEnd = condArr;
        }

        if (cadPhraseId > 0)
          Logger.Info($"AutomatizmTreeActivation(CAD): итог node={DetectedActiveLastNodeId}, " +
              $"шаг={_currentStepCount}, ветка=[{string.Join(",", ActiveBranchNodeArr)}], cadPhraseId={cadPhraseId}");

        // Обновление дерева проблем выполняет PsychicSystem через UnderstandingTreeSystem.ActivateSituation
        return DetectedActiveLastNodeId;
      }
      finally
      {
        _notAllowScanInTreeThisTime = false;
      }
    }

    /// <summary>
    /// Рекурсивный поиск по условиям
    /// </summary>
    /// <param name="level">Текущий уровень условия (0 — BaseID, 8 — CadPhraseId).</param>
    /// <param name="conditions">Оставшиеся значения условий.</param>
    /// <param name="node">Текущий узел ветки.</param>
    /// <param name="traceCad">Писать диагностику CAD-канала (только для CAD-стимула, чтобы не засорять лог вербальных стимулов).</param>
    private void ConditionAutomatizmFound(int level, List<int> conditions, AutomatizmNode node, bool traceCad = false)
    {
      if (conditions == null || conditions.Count == 0)
        return;

      // Уровень, с которого при необходимости строить ветку (если не найдём совпадение или нет детей)
      _currentStepCount = level;

      var remaining = conditions.Skip(1).ToList();

      if (traceCad)
      {
        var childValues = node.Children == null
            ? new List<int>()
            : node.Children.Select(c => GetConditionValue(c, level)).ToList();
        Logger.Info($"AutomatizmTreeActivation(CAD): узел={node.ID}, уровень={level} ({GetConditionName(level)}), " +
            $"ожидали={conditions[0]}, дети=[{string.Join(",", childValues)}]");
      }

      foreach (var child in node.Children)
      {
        int val = 0;
        switch (level)
        {
          case 0:
            val = child.BaseID;
            break;
          case 1:
            val = child.EmotionID;
            break;
          case 2:
            val = child.ActivityID;
            break;
          case 3:
            val = child.ToneMoodID;
            break;
          case 4:
            val = child.SimbolID;
            break;
          case 5:
            val = child.VerbID;
            break;
          case 6:
            val = child.CommandID;
            break;
          case 7:
            val = child.VisualID;
            break;
          case 8:
            val = child.CadPhraseId;
            break;
        }

        if (conditions[0] == val)
        {
          if (traceCad)
            Logger.Info($"AutomatizmTreeActivation(CAD): совпал уровень={level} ({GetConditionName(level)}), узел={child.ID}");
          DetectedActiveLastNodeId = child.ID;
          ActiveBranchNodeArr.Add(child.ID);
        }
        else
        {
          // Не сбрасывать на level-1: нужно строить ветку с текущего уровня (level), иначе FormingBranch создаст узел уровня 0 под уже найденным узлом
          _currentStepCount = level;
          AppGlobalState.CurrentFindAtmzStepCount = _currentStepCount;
          continue;
        }

        level++;
        _currentStepCount = level;
        AppGlobalState.CurrentFindAtmzStepCount = _currentStepCount;
        ConditionAutomatizmFound(level, remaining, child, traceCad);
        return;
      }
    }

    /// <summary>
    /// Значение условия узла на заданном уровне (для диагностики CAD-активации).
    /// </summary>
    private static int GetConditionValue(AutomatizmNode node, int level)
    {
      switch (level)
      {
        case 0: return node.BaseID;
        case 1: return node.EmotionID;
        case 2: return node.ActivityID;
        case 3: return node.ToneMoodID;
        case 4: return node.SimbolID;
        case 5: return node.VerbID;
        case 6: return node.CommandID;
        case 7: return node.VisualID;
        case 8: return node.CadPhraseId;
        default: return 0;
      }
    }

    /// <summary>
    /// Имя уровня условия (для диагностики CAD-активации).
    /// </summary>
    private static string GetConditionName(int level)
    {
      switch (level)
      {
        case 0: return "BaseID";
        case 1: return "EmotionID";
        case 2: return "ActivityID";
        case 3: return "ToneMoodID";
        case 4: return "SimbolID";
        case 5: return "VerbID";
        case 6: return "CommandID";
        case 7: return "VisualID";
        case 8: return "CadPhraseId";
        default: return "?";
      }
    }

    /// <summary>
    /// Перечисляет CadPhraseId, встречающиеся в дереве (для диагностики отказа активации CAD-стимула).
    /// </summary>
    private string DescribeCadPhraseIdsInTree()
    {
      _lock.EnterReadLock();
      try
      {
        var ids = _nodesById.Values
            .Where(n => n != null && n.CadPhraseId > 0)
            .Select(n => n.CadPhraseId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return ids.Count == 0 ? "нет" : string.Join(",", ids);
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Создание ветки, начиная с заданного узла
    /// </summary>
    private int FormingBranch(int fromId, int lastLevel, List<int> condArr)
    {
      AutomatizmNode lastNode = fromId > 0 ? GetNodeById(fromId) : Tree;
      if (lastNode == null)
        return 0;

      // Когда от корня (fromId==0) и lastLevel > 0, нельзя вешать узлы на Tree —
      // иначе все уровни (emotion, activity, …) станут прямыми детьми корня (плоское дерево).
      // Сначала привязываемся к базовой ветке (узел с BaseID), затем строим от неё.
      if (fromId == 0 && lastLevel > 0 && condArr != null && condArr.Count > 0)
      {
        int baseId = condArr[0];
        foreach (var child in Tree.Children)
        {
          if (child.BaseID == baseId)
          {
            return AddNewBranchFromNodes(1, condArr, child);
          }
        }
      }

      return AddNewBranchFromNodes(lastLevel, condArr, lastNode);
    }

    /// <summary>
    /// Создание новой ветки с новым узлом
    /// </summary>
    private int AddNewBranchFromNodes(int level, List<int> conditions, AutomatizmNode node)
    {
      if (node == null || level >= conditions.Count)
        return node?.ID ?? 0;

      int id = 0;
      int baseId = conditions[0];
      int emotionId = level > 0 ? conditions[1] : 0;
      int activityId = level > 1 ? conditions[2] : 0;
      int toneMoodId = level > 2 ? conditions[3] : 0;
      int simbolId = level > 3 ? conditions[4] : 0;
      int verbID = level > 4 ? conditions[5] : 0;
      int commandID = level > 5 ? conditions[6] : 0;
      int visualID = level > 6 ? conditions[7] : 0;
      int cadPhraseId = level > 7 ? conditions[8] : 0;

      switch (level)
      {
        case 0:
          (id, _) = CreateNewAutomatizmNode(node, 0, baseId, 0, 0, 0, 0, 0, 0, 0, 0, true);
          break;
        case 1:
          (id, _) = CreateNewAutomatizmNode(node, 0, baseId, emotionId, 0, 0, 0, 0, 0, 0, 0, true);
          break;
        case 2:
          (id, _) = CreateNewAutomatizmNode(node, 0, baseId, emotionId, activityId, 0, 0, 0, 0, 0, 0, true);
          break;
        case 3:
          (id, _) = CreateNewAutomatizmNode(node, 0, baseId, emotionId, activityId, toneMoodId, 0, 0, 0, 0, 0, true);
          break;
        case 4:
          (id, _) = CreateNewAutomatizmNode(node, 0, baseId, emotionId, activityId, toneMoodId, simbolId, 0, 0, 0, 0, true);
          break;
        case 5:
          (id, _) = CreateNewAutomatizmNode(node, 0, baseId, emotionId, activityId, toneMoodId, simbolId, verbID, 0, 0, 0, true);
          break;
        case 6:
          (id, _) = CreateNewAutomatizmNode(node, 0, baseId, emotionId, activityId, toneMoodId, simbolId, verbID, commandID, 0, 0, true);
          break;
        case 7:
          (id, _) = CreateNewAutomatizmNode(node, 0, baseId, emotionId, activityId, toneMoodId, simbolId, verbID, commandID, visualID, 0, true);
          break;
        case 8:
          (id, _) = CreateNewAutomatizmNode(node, 0, baseId, emotionId, activityId, toneMoodId, simbolId, verbID, commandID, visualID, cadPhraseId, true);
          break;
      }

      level++;
      var newNode = GetNodeById(id);
      if (newNode == null)
        return 0;

      return AddNewBranchFromNodes(level, conditions, newNode);
    }

    /// <summary>
    /// Создает последовательность уровней условий.
    /// Девятый уровень — <c>CadPhraseId</c> (CAD-канал, PLAN-4 D27): идёт последним,
    /// поэтому вербальные/командные стимулы с <c>cadPhraseId = 0</c> его поведение не меняют.
    /// </summary>
    private List<int> GetActiveConditionsArr(int lev1, int lev2, int lev3, int lev4, int lev5, int lev6, int lev7, int lev8, int lev9 = 0)
    {
      return new List<int> { lev1, lev2, lev3, lev4, lev5, lev6, lev7, lev8, lev9 };
    }

    /// <summary>
    /// Подсчитывает количество ненулевых условий
    /// </summary>
    private int GetConditionsCount(List<int> condArr)
    {
      return condArr.Count(c => c > 0);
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

    private string GetAutomatizmTreeFilePath()
    {
      return Path.Combine(_psychicDataPath, $"{AutomatizmTreeFileName}.dat");
    }

    /// <summary>
    /// Загружает дерево автоматизмов из файла.
    /// Файл должен быть сохранён в порядке обхода в глубину (родитель перед детьми), как у дерева рефлексов.
    /// Если в файле у узла ParentID=0, но по условиям он не базовая ветка — родитель восстанавливается по иерархии условий.
    /// </summary>
    private void LoadAutomatizmTree()
    {
      string filePath = GetAutomatizmTreeFilePath();

      // Если файл не существует или невалиден, создаем новый
      if (!File.Exists(filePath) || !FileValidator.IsValidAutomatizmTreeFile(filePath))
      {
        try
        {
          EnsureDataDirectory();
          var lines = new List<string>
            {
              FileValidator.FileHeaders.AutomatizmTreeFormat,
              FileValidator.FileHeaders.AutomatizmTreeFields1,
              FileValidator.FileHeaders.AutomatizmTreeFields2,
              FileValidator.FileHeaders.AutomatizmTreeFields3,
              FileValidator.FileHeaders.AutomatizmTreeFields4,
              FileValidator.FileHeaders.AutomatizmTreeFields5,
              FileValidator.FileHeaders.AutomatizmTreeFields6,
              FileValidator.FileHeaders.AutomatizmTreeFields7,
              FileValidator.FileHeaders.AutomatizmTreeFields8,
              FileValidator.FileHeaders.AutomatizmTreeFields10,
              FileValidator.FileHeaders.AutomatizmTreeFields11
            };

          File.WriteAllLines(filePath, lines);

          InitializeTree();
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
        InitializeTree();

        foreach (var line in File.ReadLines(filePath))
        {
          var trimmedLine = line.Trim();
          if (string.IsNullOrWhiteSpace(trimmedLine) || trimmedLine.StartsWith("#"))
            continue;

          var parts = trimmedLine.Split('|');
          if (parts.Length < 8)
            continue;

          if (!int.TryParse(parts[0], out int id))
            continue;

          if (!int.TryParse(parts[1], out int parentId))
            continue;

          if (!int.TryParse(parts[2], out int baseId))
            continue;

          if (!int.TryParse(parts[3], out int emotionId))
            emotionId = 0;

          if (!int.TryParse(parts[4], out int activityId))
            activityId = 0;

          if (!int.TryParse(parts[5], out int toneMoodId))
            toneMoodId = 0;

          if (!int.TryParse(parts[6], out int simbolId))
            simbolId = 0;

          if (!int.TryParse(parts[7], out int verbID))
            verbID = 0;

          int commandID = 0;
          int visualID = AgentVisualColor.White;
          int cadPhraseId = 0;
          if (parts.Length == 9)
          {
            if (int.TryParse(parts[8].Trim(), out int parsedVisualOld))
              visualID = AgentVisualColor.IsValidCode(parsedVisualOld) ? parsedVisualOld : AgentVisualColor.White;
          }
          else if (parts.Length >= 10)
          {
            if (int.TryParse(parts[8].Trim(), out int parsedCommand))
              commandID = parsedCommand;
            if (int.TryParse(parts[9].Trim(), out int parsedVisual))
              visualID = AgentVisualColor.IsValidCode(parsedVisual) ? parsedVisual : AgentVisualColor.White;
          }
          if (parts.Length >= 11)
          {
            int.TryParse(parts[10].Trim(), out cadPhraseId);
          }

          AutomatizmNode parent = GetNodeById(parentId);
          // Восстановление родителя при «плоском» файле (у всех ParentID=0): для не-базовых узлов ищем родителя по условиям
          if (parentId == 0 && !IsBaseBranchNode(baseId, emotionId, activityId, toneMoodId, simbolId, verbID, commandID, visualID, cadPhraseId))
          {
            var (pBase, pEmo, pAct, pTone, pSim, pVerb, pCommand, pVis, pCad) = GetParentCondition(baseId, emotionId, activityId, toneMoodId, simbolId, verbID, commandID, visualID, cadPhraseId);
            var (_, parentNode) = FindAutomatizmTreeNodeFromCondition(pBase, pEmo, pAct, pTone, pSim, pVerb, pCommand, pVis, pCad);
            if (parentNode != null)
              parent = parentNode;
          }

          if (parent != null)
            CreateNewAutomatizmNode(parent, id, baseId, emotionId, activityId, toneMoodId, simbolId, verbID, commandID, visualID, cadPhraseId, false);
        }
      }
      catch (Exception ex)
      {
        Logger.Error(ex.Message);
        throw;
      }
    }

    /// <summary>
    /// Узел считается базовой веткой (прямой потомок корня), если задан только BaseID и он из {-1,0,1}.
    /// </summary>
    private static bool IsBaseBranchNode(int baseId, int emotionId, int activityId, int toneMoodId, int simbolId, int verbID, int commandID, int visualID, int cadPhraseId)
    {
      return emotionId == 0 && activityId == 0 && toneMoodId == 0 && simbolId == 0 && verbID == 0 && commandID == 0 && visualID == 0 && cadPhraseId == 0
          && (baseId == -1 || baseId == 0 || baseId == 1);
    }

    /// <summary>
    /// Возвращает условия «родительского» узла (на один уровень иерархии выше).
    /// </summary>
    private static (int BaseID, int EmotionID, int ActivityID, int ToneMoodID, int SimbolID, int VerbID, int CommandID, int VisualID, int CadPhraseId) GetParentCondition(
        int baseId, int emotionId, int activityId, int toneMoodId, int simbolId, int verbID, int commandID, int visualID, int cadPhraseId)
    {
      if (cadPhraseId != 0)
        return (baseId, emotionId, activityId, toneMoodId, simbolId, verbID, commandID, visualID, 0);
      if (visualID != 0)
        return (baseId, emotionId, activityId, toneMoodId, simbolId, verbID, commandID, 0, 0);
      if (commandID != 0)
        return (baseId, emotionId, activityId, toneMoodId, simbolId, verbID, 0, 0, 0);
      if (verbID != 0)
        return (baseId, emotionId, activityId, toneMoodId, simbolId, 0, 0, 0, 0);
      if (simbolId != 0)
        return (baseId, emotionId, activityId, toneMoodId, 0, 0, 0, 0, 0);
      if (toneMoodId != 0)
        return (baseId, emotionId, activityId, 0, 0, 0, 0, 0, 0);
      if (activityId != 0)
        return (baseId, emotionId, 0, 0, 0, 0, 0, 0, 0);
      if (emotionId != 0)
        return (baseId, 0, 0, 0, 0, 0, 0, 0, 0);
      return (baseId, 0, 0, 0, 0, 0, 0, 0, 0);
    }

    /// <summary>
    /// Сохраняет дерево автоматизмов в файл
    /// </summary>
    public (bool Success, string ErrorMessage) SaveAutomatizmTree()
    {
      _lock.EnterReadLock();
      try
      {
        return SaveAutomatizmTreeNoLock();
      }
      finally
      {
        _lock.ExitReadLock();
      }
    }

    /// <summary>
    /// Возвращает строки для узла и всех его потомков (обход в глубину), как в ReflexTreeSystem.GetReflexNodeStrings.
    /// Порядок: родитель → дети, чтобы при загрузке по порядку строк родитель уже был в словаре.
    /// </summary>
    private static List<string> GetAutomatizmNodeStrings(AutomatizmNode node)
    {
      var lines = new List<string>();
      if (node.ID == 0)
        return lines;

      lines.Add($"{node.ID}|{node.ParentID}|{node.BaseID}|{node.EmotionID}|" +
                $"{node.ActivityID}|{node.ToneMoodID}|{node.SimbolID}|{node.VerbID}|{node.CommandID}|{node.VisualID}|{node.CadPhraseId}");

      foreach (var child in node.Children)
      {
        lines.AddRange(GetAutomatizmNodeStrings(child));
      }

      return lines;
    }

    /// <summary>
    /// Сохраняет дерево автоматизмов в файл (без блокировки)
    /// </summary>
    private (bool Success, string ErrorMessage) SaveAutomatizmTreeNoLock()
    {
      try
      {
        var lines = new List<string>
        {
          FileValidator.FileHeaders.AutomatizmTreeFormat,
          FileValidator.FileHeaders.AutomatizmTreeFields1,
          FileValidator.FileHeaders.AutomatizmTreeFields2,
          FileValidator.FileHeaders.AutomatizmTreeFields3,
          FileValidator.FileHeaders.AutomatizmTreeFields4,
          FileValidator.FileHeaders.AutomatizmTreeFields5,
          FileValidator.FileHeaders.AutomatizmTreeFields6,
          FileValidator.FileHeaders.AutomatizmTreeFields7,
          FileValidator.FileHeaders.AutomatizmTreeFields8,
          FileValidator.FileHeaders.AutomatizmTreeFields10,
          FileValidator.FileHeaders.AutomatizmTreeFields11
        };

        // Обход в глубину (как у дерева рефлексов): родитель всегда перед детьми — при загрузке по порядку родитель уже в словаре
        foreach (var child in Tree.Children)
        {
          lines.AddRange(GetAutomatizmNodeStrings(child));
        }

        var result = FileValidator.SafeSaveFile(
            GetAutomatizmTreeFilePath(),
            lines,
            content => FileValidator.IsValidAutomatizmTreeFile(string.Join(Environment.NewLine, content)),
            minLinesCount: 11,
            fileDescription: "дерева автоматизмов");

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
    /// Освобождает ресурсы, используемые объектом AutomatizmTreeSystem
    /// </summary>
    public void Dispose()
    {
      if (_disposed) return;
      try
      {
        SaveAutomatizmTree();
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