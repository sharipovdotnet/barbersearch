# DRAFT — политика: чат с поддержкой (support chat)

> **Черновик, не финальный юридический текст.** Публиковать только после одобрения
> владельца и юридической проверки. Реквизиты Оператора, часы работы, сроки ответа (SLA)
> и иные обязательства здесь намеренно не указаны и не придуманы.
>
> Где предполагается разместить: раздел 3 «Состав обрабатываемых данных» и/или
> раздел 4 «Цели и сроки обработки» (`frontend/src/pages/privacy-page.tsx`,
> английский каталог `frontend/src/i18n/messages/en/privacy.json`). В действующем
> тексте уже есть пункт «Поддержка» («Рассмотрение обращений… Срок: до завершения
> рассмотрения, но не более одного года»); новый срок (365 дней после закрытия по
> умолчанию) нужно согласовать с ним и при необходимости поправить оба пункта.
> Страница политики и её английский каталог в рамках среза **не изменялись**.

## Предлагаемый абзац (русский)

> **Обращения в поддержку.** Если пользователь пишет в чат с поддержкой, текст
> обращения, сообщения, выбранная тема и служебные сведения об обращении
> (даты, статус, отметки о прочтении) сохраняются в базе данных Сервиса. Они
> доступны пользователю, создавшему обращение, и администраторам, которые
> обрабатывают обращения; доступ предоставляется через Сервис после входа в
> аккаунт. Данные используются исключительно для рассмотрения и обработки
> обращения. По умолчанию закрытые обращения хранятся 365 дней с даты закрытия,
> после чего удаляются; срок хранения может быть изменён Оператором в
> установленном порядке. Текст переписки не передаётся в Telegram: в Telegram
> может направляться только служебное уведомление о новом обращении или
> сообщении без текста сообщения. Вложения, а также уведомления по электронной
> почте и push-уведомления о переписке в поддержке в настоящей версии Сервиса
> не используются.

## Proposed paragraph (English)

> **Support requests.** When a user writes in the support chat, the text of the
> request and messages, the chosen topic and service data about the request
> (dates, status, read markers) are stored in the Service's database. They are
> accessible to the user who created the request and to administrators who
> handle support requests; access is provided through the Service after signing
> in to the account. The data is used solely to review and handle the request.
> By default, closed requests are retained for 365 days from the date of closure
> and are then deleted; the retention period may be changed by the Operator in
> the established manner. The text of the conversation is not transferred to
> Telegram: only a service notification about a new request or message, without
> the message text, may be sent to Telegram. Attachments, as well as email and
> push notifications about support conversations, are not used in this version
> of the Service.

## Открытые вопросы для владельца и юристов

- Утвердить срок хранения: 365 дней после закрытия по умолчанию (настраивается
  параметром `Support:RetentionDays`) и его согласование с действующим пунктом
  «Поддержка» («до завершения рассмотрения, но не более одного года»).
- Подтвердить формулировку о доступе администраторов и о том, что автор
  сообщения администратора виден только в админке, а клиент видит подпись
  «Поддержка».
- Подтвердить формулировку о Telegram-уведомлениях без текста переписки и
  отсутствии вложений, email- и push-уведомлений в этом срезе.
- Решить, нужны ли отдельные положения о правовом основании обработки
  переписки (сейчас в разделе 2.1 упомянуто согласие при обращении в
  поддержку) и о каскадном удалении обращений при удалении аккаунта.
- Проверить, требуется ли новая редакция Политики (`PRIVACY_POLICY_VERSION` в
  `frontend/src/lib/legal.ts`) и повторное согласие пользователей.
