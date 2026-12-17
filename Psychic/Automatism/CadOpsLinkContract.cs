using System;
using System.Collections.Generic;
using System.Globalization;

namespace ISIDA.Psychic.Automatism
{
  /// <summary>
  /// Контракт <c>Params</c> образа звена CadOps-цепочки (ТЗ CadOps, ревизия 6.5, R10).
  /// Образ звена — обычный образ действий (<see cref="ISIDA.Psychic.Automatism.ActionsImagesSystem.ActionsImage"/>), у которого нет ни моторных действий,
  /// ни фразы: единственным носителем данных слайсинга являются <c>Params</c>. Движок не
  /// знает семантики CAD-реплея — он лишь переносит эти параметры в активное действие
  /// (<c>ApplyAction(..., imageParams)</c>), а хост-среда (Velum) исполняет слайс и
  /// возвращает вердикт (<see cref="AutomatismResultTracker.NotifyMotorCompletedWithAssessment"/>).
  /// </summary>
  /// <remarks>
  /// Ключи стабильны: они попадают в <c>action_images.dat</c> (формат <c>Params</c> —
  /// <c>key=value;key=value</c>) и в <c>AdaptiveAction.Params</c> хоста, поэтому переименование
  /// без синхронной правки потребителя ломает уже сохранённые цепочки.
  /// </remarks>
  public static class CadOpsLinkContract
  {
    /// <summary>Идентификатор CAD-сессии, из которой взято звено.</summary>
    public const string SessionIdKey = "session_id";

    /// <summary>Первая операция слайса (включительно), номер <c>seq</c> лога.</summary>
    public const string SeqFromKey = "seq_from";

    /// <summary>Последняя операция слайса (включительно), номер <c>seq</c> лога.</summary>
    public const string SeqToKey = "seq_to";

    /// <summary>
    /// Эталон геометрии после звена: <c>fingerprint_after</c> последней записи слайса.
    /// </summary>
    public const string FingerprintAfterKey = "fingerprint_after";

    /// <summary>Токен-последовательность звена (для отчёта и матчинга).</summary>
    public const string TokenSequenceKey = "token_sequence";

    /// <summary>
    /// Проверяет, описывает ли набор параметров звено CAD-слайса (ключи <see cref="SessionIdKey"/>,
    /// <see cref="SeqFromKey"/>, <see cref="SeqToKey"/> присутствуют и границы корректны).
    /// </summary>
    /// <param name="imageParams">Параметры образа/действия (может быть <c>null</c>).</param>
    /// <returns><c>true</c>, если параметры описывают CAD-звено.</returns>
    public static bool IsCadLinkParams(Dictionary<string, string> imageParams)
    {
      int seqFrom;
      int seqTo;
      return TryResolve(imageParams, out _, out seqFrom, out seqTo, out _);
    }

    /// <summary>
    /// Разбирает параметры CAD-звена.
    /// </summary>
    /// <param name="imageParams">Параметры образа/действия (может быть <c>null</c>).</param>
    /// <param name="sessionId">Идентификатор сессии (пустой — ключа нет).</param>
    /// <param name="seqFrom">Первая операция слайса (0 — ключа нет или значение не число).</param>
    /// <param name="seqTo">Последняя операция слайса (0 — ключа нет или значение не число).</param>
    /// <param name="fingerprintAfter">Эталон геометрии после звена (пустая строка — ключа нет).</param>
    /// <returns><c>true</c>, если слайс описан корректно (<c>seqFrom &gt; 0</c> и <c>seqTo &gt;= seqFrom</c>).</returns>
    public static bool TryResolve(
        Dictionary<string, string> imageParams,
        out string sessionId,
        out int seqFrom,
        out int seqTo,
        out string fingerprintAfter)
    {
      sessionId = string.Empty;
      seqFrom = 0;
      seqTo = 0;
      fingerprintAfter = string.Empty;

      if (imageParams == null || imageParams.Count == 0)
        return false;

      sessionId = ReadString(imageParams, SessionIdKey);
      fingerprintAfter = ReadString(imageParams, FingerprintAfterKey);

      if (!TryReadInt(imageParams, SeqFromKey, out seqFrom))
        return false;

      if (!TryReadInt(imageParams, SeqToKey, out seqTo))
        return false;

      return seqFrom > 0 && seqTo >= seqFrom;
    }

    /// <summary>
    /// Формирует <c>Params</c> образа звена по контракту (значения санитизируются:
    /// формат персистенции использует <c>;</c> как разделитель без экранирования).
    /// </summary>
    /// <param name="sessionId">Идентификатор сессии.</param>
    /// <param name="tokenSequence">Токен-последовательность звена (пусто — ключ не пишется).</param>
    /// <param name="fingerprintAfter">Эталон геометрии после звена (пусто — ключ не пишется).</param>
    /// <param name="seqFrom">Первая операция слайса.</param>
    /// <param name="seqTo">Последняя операция слайса.</param>
    /// <returns>Словарь параметров образа звена.</returns>
    public static Dictionary<string, string> BuildLinkParams(
        string sessionId,
        string tokenSequence,
        string fingerprintAfter,
        int seqFrom,
        int seqTo)
    {
      var @params = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

      if (!string.IsNullOrEmpty(sessionId))
        @params[SessionIdKey] = Sanitize(sessionId);

      if (!string.IsNullOrEmpty(tokenSequence))
        @params[TokenSequenceKey] = Sanitize(tokenSequence);

      if (!string.IsNullOrEmpty(fingerprintAfter))
        @params[FingerprintAfterKey] = Sanitize(fingerprintAfter);

      @params[SeqFromKey] = seqFrom.ToString(CultureInfo.InvariantCulture);
      @params[SeqToKey] = seqTo.ToString(CultureInfo.InvariantCulture);

      return @params;
    }

    /// <summary>
    /// Приводит значение параметра к формату <c>Params</c>: символ <c>;</c> заменяется на <c>,</c>
    /// (разделитель формата не экранируется).
    /// </summary>
    /// <param name="value">Исходное значение.</param>
    /// <returns>Значение без символов <c>;</c>.</returns>
    public static string Sanitize(string value)
    {
      return string.IsNullOrEmpty(value) ? string.Empty : value.Replace(';', ',');
    }

    private static string ReadString(Dictionary<string, string> imageParams, string key)
    {
      string value;
      if (imageParams.TryGetValue(key, out value) && !string.IsNullOrEmpty(value))
        return value;

      return string.Empty;
    }

    private static bool TryReadInt(Dictionary<string, string> imageParams, string key, out int value)
    {
      value = 0;
      string raw = ReadString(imageParams, key);
      return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }
  }
}