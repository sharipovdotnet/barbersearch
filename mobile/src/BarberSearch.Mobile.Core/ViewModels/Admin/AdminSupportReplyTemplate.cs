namespace BarberSearch.Mobile.Core.ViewModels.Admin;

/// <summary>
/// Заготовка ответа оператора в обращение поддержки.
/// </summary>
/// <remarks>
/// Повторяет <c>AdminSupportReplyTemplate</c> веба (<c>frontend/src/lib/admin-support.ts</c>):
/// нажатие вставляет <see cref="Text"/> в поле ответа и ничего не отправляет — оператор
/// дописывает детали и отправляет сам. Идентификатор задаёт порядок и узнаваемость шаблона,
/// подпись и текст уже переведены <c>Loc.T</c> на момент вызова
/// <see cref="Formatting.AdminSupportText.ReplyTemplates"/>.
/// </remarks>
/// <param name="Id">Идентификатор шаблона: <c>greeting</c>, <c>checking</c> или <c>closing</c>.</param>
/// <param name="Label">Короткая подпись кнопки.</param>
/// <param name="Text">Текст, который вставляется в поле ответа.</param>
public sealed record AdminSupportReplyTemplate(string Id, string Label, string Text);
