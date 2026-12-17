using ISIDA.Common;
using System;
using System.Linq;
using static ISIDA.Actions.AdaptiveActionsSystem;

namespace ISIDA.Psychic.Automatism
{
  /// <summary>
  /// Причина отказа в исполнении автоматизма. Единственное разрешающее значение — <see cref="None"/>.
  /// </summary>
  /// <remarks>
  /// Значения стабильны: они попадают в короткий лог и в диагностику хостов, поэтому переименование
  /// без синхронной правки потребителей недопустимо.
  /// </remarks>
  public enum AutomatizmBlockReason
  {
    /// <summary>Исполнение разрешено.</summary>
    None = 0,

    /// <summary>Моторика подавлена: сон или иной режим, запрещающий внешние действия.</summary>
    Sleep = 1,

    /// <summary>Внешняя среда хоста в режиме деградации.</summary>
    HostDegraded = 2,

    /// <summary>Автоматизм не передан (null).</summary>
    NullAutomatizm = 3,

    /// <summary>Полезность отрицательна — автоматизм заблокирован обучением.</summary>
    NegativeUsefulness = 4,

    /// <summary>Не найден образ действий автоматизма.</summary>
    MissingActionsImage = 5,

    /// <summary>В образе действий нет ни моторных действий, ни фразы.</summary>
    EmptyActions = 6,

    /// <summary>Вербальный автоматизм без моторных действий, но действие по умолчанию не задано.</summary>
    NoDefaultAdaptiveAction = 7,

    /// <summary>Этот же автоматизм уже запускался на текущем пульсе (защита от дубля).</summary>
    DuplicateInSamePulse = 8,

    /// <summary>Внутренняя ошибка при проверке предусловий.</summary>
    InternalError = 9
  }

  /// <summary>
  /// Контекст вызова исполнения автоматизма: пульс, уровень осмысления и снимок режимов.
  /// </summary>
  /// <remarks>
  /// Снимок режимов делается один раз на пульсе (<see cref="Create"/>), чтобы все проверки гейта
  /// видели согласованное состояние, даже если флаги меняются параллельно.
  /// </remarks>
  public readonly struct AutomatizmExecutionContext
  {
    /// <summary>Пульс, на котором запрашивается исполнение.</summary>
    public int Pulse { get; }

    /// <summary>
    /// Уровень, породивший действие: 0 — штатный автоматизм, 1 — уровень 1 осмысления,
    /// 2 — уровень 2, 3 — циклы мышления.
    /// </summary>
    public int Level { get; }

    /// <summary>Запуск помечен как эхо-комментарий (стадия 3): действие не диспатчится в среду.</summary>
    public bool EchoCommentary { get; }

    /// <summary>Моторика подавлена (сон).</summary>
    public bool SuppressExternalMotor { get; }

    /// <summary>Внешняя среда хоста в режиме деградации.</summary>
    public bool HostEnvironmentDegraded { get; }

    /// <summary>ID последнего запущенного автоматизма (0 — нет).</summary>
    public int LastRanAutomatizmId { get; }

    /// <summary>Пульс последнего запуска автоматизма (0 — не было).</summary>
    public int LastRanPulse { get; }

    /// <summary>ID действия по умолчанию для вербальных автоматизмов (0 — не задано).</summary>
    public int DefaultAdaptiveActionId { get; }

    /// <summary>
    /// Создаёт контекст со снимком текущих режимов движка.
    /// </summary>
    /// <param name="level">Уровень, породивший действие (0 — штатный, 1–3 — осмысление/мышление).</param>
    /// <param name="echoCommentary">Признак эхо-комментария стадии 3.</param>
    /// <param name="suppressExternalMotor">
    /// Признак подавления моторики. Передаётся вызывающим: гейт не обращается к синглтонам,
    /// снимок режима делает тот, у кого уже есть ссылка на оркестратор сна.
    /// </param>
    /// <returns>Заполненный контекст.</returns>
    public static AutomatizmExecutionContext Create(int level, bool echoCommentary, bool suppressExternalMotor)
    {
      var (lastId, lastPulse) = AppGlobalState.GetAutomatizmInfo();

      return new AutomatizmExecutionContext(
          GlobalTimer.GlobalPulsCount,
          level,
          echoCommentary,
          suppressExternalMotor,
          AppGlobalState.HostEnvironmentDegraded,
          lastId,
          lastPulse,
          AppGlobalState.DefaultAdaptiveActionId);
    }

    /// <summary>
    /// Создаёт контекст с явными значениями. Используется тестами и вызовами из нештатных точек.
    /// </summary>
    /// <param name="pulse">Пульс запроса.</param>
    /// <param name="level">Уровень, породивший действие.</param>
    /// <param name="echoCommentary">Признак эхо-комментария.</param>
    /// <param name="suppressExternalMotor">Моторика подавлена.</param>
    /// <param name="hostEnvironmentDegraded">Среда хоста деградировала.</param>
    /// <param name="lastRanAutomatizmId">ID последнего запущенного автоматизма.</param>
    /// <param name="lastRanPulse">Пульс последнего запуска.</param>
    /// <param name="defaultAdaptiveActionId">ID действия по умолчанию.</param>
    public AutomatizmExecutionContext(
        int pulse,
        int level,
        bool echoCommentary,
        bool suppressExternalMotor,
        bool hostEnvironmentDegraded,
        int lastRanAutomatizmId,
        int lastRanPulse,
        int defaultAdaptiveActionId)
    {
      Pulse = pulse;
      Level = level;
      EchoCommentary = echoCommentary;
      SuppressExternalMotor = suppressExternalMotor;
      HostEnvironmentDegraded = hostEnvironmentDegraded;
      LastRanAutomatizmId = lastRanAutomatizmId;
      LastRanPulse = lastRanPulse;
      DefaultAdaptiveActionId = defaultAdaptiveActionId;
    }
  }

  /// <summary>
  /// Единая точка предусловий исполнения автоматизма.
  /// </summary>
  /// <remarks>
  /// До этого класса проверки были разложены между <see cref="PsychicSystem"/> и
  /// <see cref="AutomatismExecutionService"/>, причём часть дублировалась. Здесь собран один список
  /// причин отказа: любой вызывающий получает не «bool», а классифицированную причину, которую можно
  /// записать в лог, отдать на пульт и проверить тестом.
  /// <para>
  /// Порядок проверок фиксирован: сначала системные (сон, деградация среды, null), затем предметные
  /// (полезность, образ действий, содержимое), затем защита от дубля.
  /// </para>
  /// </remarks>
  public static class AutomatizmExecutionGate
  {
    /// <summary>
    /// Проверяет, разрешено ли исполнение автоматизма в данном контексте.
    /// </summary>
    /// <param name="automatizm">Проверяемый автоматизм (может быть null).</param>
    /// <param name="context">Контекст вызова: пульс, уровень, снимок режимов.</param>
    /// <param name="actionsImagesSystem">Система образов действий; нужна для проверки содержимого образа.</param>
    /// <param name="detail">Человекочитаемое пояснение причины (пустая строка при <see cref="AutomatizmBlockReason.None"/>).</param>
    /// <returns>Причина отказа; <see cref="AutomatizmBlockReason.None"/> — исполнение разрешено.</returns>
    public static AutomatizmBlockReason CanAutoExecute(
        Automatizm automatizm,
        AutomatizmExecutionContext context,
        ActionsImagesSystem actionsImagesSystem,
        out string detail)
    {
      detail = string.Empty;

      try
      {
        if (context.SuppressExternalMotor)
        {
          detail = "моторика подавлена (сон)";
          return AutomatizmBlockReason.Sleep;
        }

        if (context.HostEnvironmentDegraded)
        {
          detail = "внешняя среда хоста в режиме деградации";
          return AutomatizmBlockReason.HostDegraded;
        }

        if (automatizm == null)
        {
          detail = "автоматизм не передан";
          return AutomatizmBlockReason.NullAutomatizm;
        }

        if (automatizm.Usefulness < 0)
        {
          detail = "полезность " + automatizm.Usefulness + " (заблокирован обучением)";
          return AutomatizmBlockReason.NegativeUsefulness;
        }

        if (actionsImagesSystem == null)
        {
          detail = "система образов действий не установлена";
          return AutomatizmBlockReason.InternalError;
        }

        var actionsImage = actionsImagesSystem.GetActionsImage(automatizm.ActionsImageID);
        if (actionsImage == null)
        {
          detail = "не найден образ действий ID=" + automatizm.ActionsImageID;
          return AutomatizmBlockReason.MissingActionsImage;
        }

        bool hasActions = actionsImage.ActIdList != null && actionsImage.ActIdList.Any();
        bool hasPhrase = actionsImage.PhraseIdList != null && actionsImage.PhraseIdList.Any();

        // Звено CadOps-цепочки (ТЗ CadOps R10): образ рецепта дельты не содержит ни моторных
        // действий, ни фразы — данные слайса живут в Params. Мотор такого звена исполняет хост,
        // движку нужен только носитель действия (DefaultAdaptiveActionId) для переноса Params.
        bool isCadLink = CadOpsLinkContract.IsCadLinkParams(actionsImage.Params);

        if (!hasActions && !hasPhrase && !isCadLink)
        {
          detail = "образ действий ID=" + automatizm.ActionsImageID + " пуст (нет ни действий, ни фразы)";
          return AutomatizmBlockReason.EmptyActions;
        }

        if (!hasActions && context.DefaultAdaptiveActionId <= 0)
        {
          detail = isCadLink
              ? "звено CadOps без действия-носителя (DefaultAdaptiveActionId не задан)"
              : "вербальный автоматизм без действия по умолчанию";
          return AutomatizmBlockReason.NoDefaultAdaptiveAction;
        }

        // Защита от дубля: тот же автоматизм на том же пульсе — это повторная активация дерева
        // в рамках одного пульса (например, стимул + изменение гомеостаза). Второй запуск не нужен.
        if (automatizm.ID > 0
            && context.LastRanAutomatizmId == automatizm.ID
            && context.LastRanPulse == context.Pulse)
        {
          detail = "автоматизм ID=" + automatizm.ID + " уже запускался на пульсе " + context.Pulse;
          return AutomatizmBlockReason.DuplicateInSamePulse;
        }

        return AutomatizmBlockReason.None;
      }
      catch (Exception ex)
      {
        detail = "ошибка проверки предусловий: " + ex.Message;
        return AutomatizmBlockReason.InternalError;
      }
    }

    /// <summary>
    /// Сопоставляет уровень осмысления источнику активации действия.
    /// </summary>
    /// <param name="level">Уровень: 0 — штатный, 1 — уровень 1, 2 — уровень 2, 3 — мышление.</param>
    /// <param name="isVerbalResponse">Ответ содержит фразу (влияет только на «штатный» уровень).</param>
    /// <returns>Источник активации для <see cref="ActionActivationSource"/>.</returns>
    public static ActionActivationSource ResolveActivationSource(int level, bool isVerbalResponse)
    {
      switch (level)
      {
        case 1:
          return ActionActivationSource.AutomatizmLevel1;
        case 2:
          return ActionActivationSource.AutomatizmLevel2;
        case 3:
          return ActionActivationSource.AutomatizmThinking;
        default:
          return isVerbalResponse
              ? ActionActivationSource.AutomatizmVerbalResponse
              : ActionActivationSource.Automatizm;
      }
    }
  }
}
