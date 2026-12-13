using ISIDA.Common;
using ISIDA.Psychic.Automatism;

namespace ISIDA.Psychic.Automatism
{
  /// <summary>
  /// Стартовая полезность автоматизмов при создании (эхо vs сдвиг/обычный),
  /// шаг надёжности по стадии и порог пассивации.
  /// </summary>
  /// <remarks>
  /// Раньше оценка результата была линейной (<c>Usefulness += assessment</c>): автоматизм с
  /// <c>Usefulness = 0</c> после одного негативного отклика уходил в −1 и терял штатность.
  /// Здесь вводится стадийная инерция: шаг изменения уверенности зависит от стадии, а блокировка
  /// наступает по накопленному правилу (<see cref="TryPassivate"/>), а не по любому негативу.
  /// <para>
  /// <see cref="Automatizm.Count"/> при этом не влияет на факт запуска — запуск по-прежнему определяют
  /// <c>Belief == 2</c> и <c>Usefulness &gt;= 0</c>; <c>Count</c> влияет на порог пассивации и на конкурс
  /// штатных в <see cref="AutomatizmSystem.AfterAutomatizmUsefulnessUpdated"/>.
  /// </para>
  /// <para>
  /// Решение о пассивации принимает <b>только</b> запас надёжности <see cref="Automatizm.Count"/>:
  /// <see cref="TryPassivate"/> списывает шаг стадии и гасит автоматизм при <c>Count &lt; 0</c>.
  /// <see cref="Automatizm.Usefulness"/> порогом не служит — иначе на стадии 2 автоматизм гас бы от
  /// двух слабых негативов (2 → 1 → 0) независимо от того, сколько запаса осталось, и весь слой
  /// надёжности превратился бы в лог. Стадийность инерции при этом задаётся не порогом, а числом
  /// переживаемых промахов (<see cref="GetToleratedNegatives"/>): чем старше стадия, тем больше
  /// промахов реакция выдерживает. Стартовый запас надёжности задаёт <see cref="GetInitialCount"/>.
  /// </para>
  /// </remarks>
  public static class AutomatizmConsolidationService
  {
    /// <summary>
    /// Роль при создании автоматизма (стартовая полезность).
    /// Belief=2 (штатный) задаётся отдельно через <see cref="AutomatizmSystem.SetAutomatizmBelief"/>.
    /// </summary>
    public enum AutomatizmCreationRole
    {
      /// <summary>Обычное создание.</summary>
      Default = 0,
      /// <summary>Зеркальный «сдвиг» Sₙ₋₁→Sₙ.</summary>
      Shift = 1,
      /// <summary>Зеркальное эхо S→S: полезность 0 на всех стадиях.</summary>
      Echo = 2
    }

    /// <summary>Начальная полезность по роли и стадии.</summary>
    /// <param name="role">Роль создания автоматизма.</param>
    /// <param name="evolutionStage">Текущая стадия развития.</param>
    /// <returns>Стартовая полезность.</returns>
    /// <remarks>
    /// Эхо всегда стартует с 0 (повтор без собственного вклада). Остальные роли на стадиях закрепления
    /// получают запас уверенности (2 на стадии 2, 1 на стадии 3), иначе стадийная инерция
    /// <see cref="TryPassivate"/> сразу же отбрасывала бы новый автоматизм при первом слабом негативе —
    /// на младших стадиях «прошёл порог» означает «проверен средой», и этот запас и есть проверка.
    /// На стадии 4+ автоматизм стартует нейтрально: там уверенность набирается прогнозом, а не стартом.
    /// </remarks>
    public static int GetInitialUsefulness(AutomatizmCreationRole role, int evolutionStage)
    {
      if (role == AutomatizmCreationRole.Echo)
        return 0;

      switch (evolutionStage)
      {
        case 2:
          return 2;
        case 3:
          return 1;
        default:
          return 0;
      }
    }

    /// <summary>
    /// Сколько промахов подряд переживает автоматизм на стадии закрепления (2).
    /// </summary>
    /// <remarks>
    /// Стадия закрепления — это «реакция проверена средой, но ещё не укоренилась». Два промаха она
    /// переживает, третий считается опровержением проверенности. Это восстанавливает поведение до
    /// введения стадийной инерции (2 → 1 → 0 → −1): раньше гасил именно третий негатив, но происходило
    /// это по линейному инкременту полезности, а не по исчерпанию надёжности. Число — предмет калибровки
    /// по сценарным прогонам.
    /// </remarks>
    private const int ToleratedNegativesAtConsolidationStage = 2;

    /// <summary>
    /// Сколько промахов подряд переживает автоматизм на стадии осмысления (3).
    /// </summary>
    /// <remarks>
    /// Один промах на этой стадии означает «реакция подошла не всегда», а не «реакция неверна»,
    /// поэтому терпение больше, чем на стадии закрепления.
    /// </remarks>
    private const int ToleratedNegativesAtMeaningStage = 3;

    /// <summary>
    /// Сколько промахов подряд переживает зрелый автоматизм (стадия 4+).
    /// </summary>
    /// <remarks>
    /// Верхняя граница терпения: укоренившаяся реакция не выбрасывается из-за серии редких промахов
    /// в обычном диалоге. Дальше растить нельзя — на стадии 4+ шаг надёжности равен 1, и слишком
    /// большой запас сделал бы пассивацию недостижимой при любой реальной серии.
    /// </remarks>
    private const int ToleratedNegativesAtMatureStages = 4;

    /// <summary>
    /// Максимальный запас надёжности <see cref="Automatizm.Count"/> на данной стадии.
    /// </summary>
    /// <param name="evolutionStage">Текущая стадия развития.</param>
    /// <returns>Верхняя граница <see cref="Automatizm.Count"/>.</returns>
    /// <remarks>
    /// Запас измеряется в единицах надёжности, а цена одной ошибки — <see cref="GetReliabilityStep"/>.
    /// Потолок нужен, чтобы подтверждения не накапливались бесконечно: без насыщения серия успешных
    /// откликов поднимала бы надёжность до значений, при которых пассивация недостижима в принципе.
    /// <para>
    /// Число переживаемых промахов растёт со стадией (<see cref="GetToleratedNegatives"/>), а шаг стадии
    /// только пересчитывает этот запас в единицы надёжности. Именно поэтому стадийная инерция здесь
    /// осмысленна: при константном терпении шаг стадии лишь масштабировал бы шкалу и число гасящих
    /// промахов было бы одинаковым на всех стадиях — то есть инерции не было бы вовсе.
    /// </para>
    /// <para>
    /// Ограничение действует и на стадии 4+, хотя там слабый негатив штатность не снимает: потолок
    /// сохраняет сопоставимость надёжности в конкурсе штатных
    /// (<see cref="AutomatizmSystem.ReconcileStaffAfterNegativeUsefulnessNoLock"/>).
    /// </para>
    /// </remarks>
    public static int GetMaxCount(int evolutionStage)
    {
      return GetToleratedNegatives(evolutionStage) * GetReliabilityStep(evolutionStage);
    }

    /// <summary>
    /// Сколько слабых негативов подряд автоматизм переживает штатным на данной стадии.
    /// </summary>
    /// <param name="evolutionStage">Текущая стадия развития.</param>
    /// <returns>Число переживаемых промахов (1 и больше).</returns>
    /// <remarks>
    /// Пассивация наступает на промахе <c>терпение + 1</c>: запас заполнен на «терпение × шаг»,
    /// расход — по шагу, порог — <c>Count &lt; 0</c> (<see cref="TryPassivate"/>).
    /// <para>
    /// Стадия закрепления (2) самая нетерпеливая: реакция ещё не укоренилась и проверяется средой
    /// жёстко. Стадия осмысления (3) терпит больше. Зрелые стадии терпят больше всех — укоренившаяся
    /// реакция не выбрасывается из-за редких промахов. Числа подлежат калибровке по сценарным прогонам;
    /// форма правила (единый порог по запасу) при этом не меняется.
    /// </para>
    /// </remarks>
    public static int GetToleratedNegatives(int evolutionStage)
    {
      switch (evolutionStage)
      {
        case 2:
          return ToleratedNegativesAtConsolidationStage;
        case 3:
          return ToleratedNegativesAtMeaningStage;
        default:
          return ToleratedNegativesAtMatureStages;
      }
    }

    /// <summary>
    /// Стартовый запас надёжности <see cref="Automatizm.Count"/> по роли и стадии.
    /// </summary>
    /// <param name="role">Роль создания автоматизма.</param>
    /// <param name="evolutionStage">Текущая стадия развития.</param>
    /// <returns>Начальное значение <see cref="Automatizm.Count"/>.</returns>
    /// <remarks>
    /// Запас надёжности — сколько негативных откликов автоматизм выдержит, прежде чем его отбросит.
    /// Он обязан быть заполнен при создании: при <c>Count = 0</c> первое же расходование уводит его в
    /// ноль, и пассивация (<see cref="TryPassivate"/>) сводится к «два негатива и выбыл» независимо от
    /// стадии — стадийный шаг (<see cref="GetReliabilityStep"/>) на гашение не влияет вовсе.
    /// <para>
    /// На стадиях закрепления автоматизм стартует с полным запасом (<see cref="GetMaxCount"/>): он
    /// «проверен средой» уже фактом своего создания. Эхо стартует с нулём — повтор без собственного
    /// вклада не копит репутацию и выбывает с первого промаха. На стадии 4+ запас тоже заполняется,
    /// хотя там пассивация слабым негативом не срабатывает: значение живёт в конкурсе штатных.
    /// </para>
    /// <para>
    /// Запас при создании заполнен полностью на всех стадиях, поэтому терпение
    /// (<see cref="GetToleratedNegatives"/>) действует и для «свежего» автоматизма: стадия 2 переживает
    /// два промаха, стадия 3 — три, стадия 4+ — четыре.
    /// </para>
    /// </remarks>
    public static int GetInitialCount(AutomatizmCreationRole role, int evolutionStage)
    {
      if (role == AutomatizmCreationRole.Echo)
        return 0;

      return GetMaxCount(evolutionStage);
    }

    /// <summary>
    /// Шаг надёжности: цена одного отклика в единицах <see cref="Automatizm.Count"/>.
    /// </summary>
    /// <param name="evolutionStage">Текущая стадия развития.</param>
    /// <returns>Величина шага (1 и больше).</returns>
    /// <remarks>
    /// Смысл: на стадии закрепления базовых реакций одна ошибка стоит дорого (шаг 5), на стадии
    /// осмысления реакция пересматривается осторожно (шаг 1). Числа подлежат калибровке по сценарным
    /// прогонам — это гипотеза о форме зависимости, а не перенос константы из прототипа.
    /// Шаг относится к надёжности (Count), а не к полезности: шкала Usefulness ±10 двигается на 1.
    /// <para>
    /// Шаг применяется симметрично: столько же списывается за промах (<see cref="TryPassivate"/>) и
    /// столько же возвращается за подтверждение. Именно поэтому запас (<see cref="GetMaxCount"/>) задан
    /// как «число ошибок × шаг»: иначе запас и цена ошибки жили бы в разных шкалах.
    /// </para>
    /// </remarks>
    public static int GetReliabilityStep(int evolutionStage)
    {
      switch (evolutionStage)
      {
        case 2:
          return 5;
        case 3:
          return 2;
        default:
          return 1;
      }
    }

    /// <summary>
    /// Применяет негативный отклик к автоматизму с учётом стадийной инерции.
    /// </summary>
    /// <param name="automatizm">Автоматизм, получивший негативную оценку.</param>
    /// <param name="negativeEffect">Эффект отклика (отрицательное или нулевое значение).</param>
    /// <param name="evolutionStage">Текущая стадия развития.</param>
    /// <returns>true, если автоматизм пассивирован (Usefulness = −1).</returns>
    /// <remarks>
    /// <para>
    /// Сильный негатив (<c>effect &lt; −5</c>) пассивирует сразу на любой стадии — это единственное
    /// условие, перенесённое из прототипа без пересчёта: «катастрофа не обсуждается».
    /// </para>
    /// <para>
    /// Отбрасывание идёт по исчерпанию надёжности (<see cref="Automatizm.Count"/>): запас
    /// <see cref="GetMaxCount"/> рассчитан как «<see cref="GetToleratedNegatives"/> промаха × шаг»,
    /// поэтому пассивация наступает на промахе <c>терпение + 1</c> — три на стадии 2, четыре на стадии 3,
    /// пять на стадии 4+. Убеждённость при этом тоже падает, но порогом не служит — иначе решение
    /// сводилось бы к «два негатива и выбыл» и стадийный шаг на гашение не влиял бы.
    /// </para>
    /// <para>
    /// <see cref="Automatizm.Count"/> не уходит ниже нуля: он участвует в конкурсе штатных
    /// (<see cref="AutomatizmSystem.ReconcileStaffAfterNegativeUsefulnessNoLock"/>) как приоритет,
    /// и отрицательное значение там бессмысленно.
    /// </para>
    /// </remarks>
    public static bool TryPassivate(Automatizm automatizm, int negativeEffect, int evolutionStage)
    {
      if (automatizm == null)
        return false;

      // Уже пассивированный: продолжаем копить уверенность в негативе.
      if (automatizm.Usefulness < 0)
      {
        automatizm.Usefulness -= 1;
        automatizm.Count += 1;
        return true;
      }

      if (negativeEffect < -5)
      {
        automatizm.Usefulness = -1;
        automatizm.Count = 1;
        return true;
      }

      // Одна ошибка — ровно шаг стадии в единицах надёжности. Запас (GetMaxCount) задан как
      // «число переживаемых промахов × шаг», поэтому шкалы совпадают.
      automatizm.Count -= GetReliabilityStep(evolutionStage);

      if (automatizm.Usefulness > 0)
        automatizm.Usefulness -= 1;

      // Порог одинаков для всех стадий: автоматизм отбрасывается, когда исчерпан запас надёжности.
      // Стадия влияет не на сам порог, а на число переживаемых промахов (GetToleratedNegatives) и на
      // цену промаха (GetReliabilityStep). Делать порог зависимым от стадии отдельно нельзя — тогда
      // решение по слабому негативу на стадии 4+ не наступало бы никогда и реакция становилась
      // неубиваемой; стадийность инерции живёт именно в числах запаса.
      if (automatizm.Count < 0)
      {
        automatizm.Usefulness = -1;
        automatizm.Count = 1;
        return true;
      }

      return false;
    }
  }
}