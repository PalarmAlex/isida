namespace ISIDA.Psychic.Automatism
{
  /// <summary>
  /// Вердикт первого уровня осмысления по прогнозу эпизодической памяти.
  /// </summary>
  public enum AutomatizmLevel1Verdict
  {
    /// <summary>Прогноза нет: штатный исполняется без проверки.</summary>
    ExecuteWithoutData = 0,

    /// <summary>Уверенный положительный прогноз: штатный утверждён.</summary>
    ExecuteWithConfidence = 1,

    /// <summary>Уверенный отрицательный прогноз: штатный не исполняется, проблема уходит на уровень 2.</summary>
    DeferToLevel2 = 2
  }

  /// <summary>
  /// Правило арбитража уровня 1: что делать со штатным автоматизмом при данном прогнозе.
  /// </summary>
  /// <remarks>
  /// Вынесено из <see cref="PsychicSystem.ProcessLevel1"/> отдельным типом, чтобы таблица решений
  /// проверялась тестом без сборки всего движка. Условие <c>Danger</c> сюда не входит: при опасности
  /// вызывающий вообще не считает прогноз и исполняет штатный безусловно.
  /// <para>
  /// Правило намеренно узкое: сомнение возникает только при наличии прямого правила с отрицательным
  /// эффектом. Расширять его до «нет данных — значит сомнение» нельзя: <see cref="AutomatizmLevel1Verdict.DeferToLevel2"/>
  /// выставляет <c>NeedThinkingAboutAutomatizm</c>, а это рабочий триггер циклов мышления, а не метка наблюдения.
  /// </para>
  /// </remarks>
  public static class AutomatizmLevel1Arbitration
  {
    /// <summary>
    /// Выбирает вердикт по результату прогноза.
    /// </summary>
    /// <param name="accuracy">Точность прогноза: 0 — прямых правил нет, 1..4 — уровень совпадения контекста.</param>
    /// <param name="effect">Суммарный эффект прогноза (отрицательный — ожидается ухудшение).</param>
    /// <returns>Вердикт уровня 1.</returns>
    public static AutomatizmLevel1Verdict Decide(int accuracy, int effect)
    {
      if (accuracy <= 0)
        return AutomatizmLevel1Verdict.ExecuteWithoutData;

      if (effect < 0)
        return AutomatizmLevel1Verdict.DeferToLevel2;

      return AutomatizmLevel1Verdict.ExecuteWithConfidence;
    }
  }
}
