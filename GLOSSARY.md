# BarberSearch

The product's domain, shared by the backend, the web client and the mobile app: a beauty
discovery and online-booking service. A Customer searches for a professional, picks a salon and
a service, and books a time slot.

## People and accounts

**User**:
An account that can sign in. Every User has exactly one role.
_Avoid_: Account, member, person

**Email**:
The canonical address of a User, unique across all Users and used to identify the account — the
confirmation and password-reset letters go to it. Two spellings of the same address are one Email.
_Avoid_: E-mail, mail, login

**Phone Number**:
The optional mobile phone of a User. Only Russian mobile numbers qualify: a landline, a foreign
number or a Salon's contact telephone is not a Phone Number. Two spellings of the same number are
the same Phone Number, and it can be verified independently of the Email.
_Avoid_: Contact phone, mobile, cell

**Customer**:
A User who books services. The default role.
_Avoid_: Client, buyer

**Barber**:
A User who provides services in one or more salons — the platform's umbrella role for any hair
professional: a barber, a hairdresser or a colourist. The role keeps this name in the code and in
domain text; the Russian interface calls the person «мастер» (see Мастер / Professional).
_Avoid_: Master (as the role name), stylist, hairdresser, colourist

**Admin**:
A User who manages the catalogue and grants sensitive attributes. An Admin may also handle Support
Requests as a Support Operator; that is a function of the role, not a fourth role.

**Barber Profile**:
The public identity of a Barber: display name, experience, bio, ratings, portfolio, prices and
weekly availability. A User without a Barber Profile is not a Barber.
_Avoid_: Master card, barber card

**Barber Request**:
A Customer's application for the Barber role. A Customer has at most one active request; an
administrator approves it or rejects it with a reason. It grants no rights by itself: the role
changes only on approval, and the Barber Profile is created afterwards. Not the same as a Barber
Profile.
_Avoid_: Barber application, role request

**Grade**:
A rank of a Barber (Intern … Barbershop Owner). A Barber chooses one of the assigned grades when
creating the profile; an administrator can change or clear it. It grants no rights.

_Avoid_: Level, rank, tier

## Places

**Salon**:
A place where a Barber receives Customers, with an address, coordinates and one time zone that
it opens and closes in. Its trade format — a barbershop, a hairdressing salon, a colour studio or
a beauty salon (see Salon Type) — and the way the place is arranged (see Place Kind) are two
independent classifications, and neither decides the other.
_Avoid_: Shop, branch, location

**Place Kind**:
The kind of a Salon: Salon (a barbershop), RentalStudio (a studio that rents chairs to other
Barbers), SoloStudio (one master's cabinet), Home (reception at a residential address) or Mobile
(the Barber travels to the Customer, so the Salon's Address is the service area). It does not
decide where the Salon is visible — that is IsListed.

_Avoid_: Venue type, place type, category

**Salon Type**:
The trade format of a Salon — the kind of establishment it is: Barbershop, HairdressingSalon,
ColorStudio or BeautySalon (a beauty salon that works with hair). It is not Place Kind: Place Kind
says how the place is arranged, while the trade format says what the establishment is, so a
HairdressingSalon can be a staffed Salon, a solo cabinet or a Mobile place. The format is chosen
when the Salon is created and never changes afterwards; the Salon's name, its services and the
Barbers working there do not redefine it.
_Avoid_: Salon category, establishment type, salon format

**Listed Place**:
A Salon (`IsListed = true`) that appears in the public catalogue and therefore passes moderation
before it is published. Only a barbershop or a rental studio is always listed; a solo cabinet may
be listed by the Barber's choice, and a Home or a Mobile place never is. An unlisted Salon skips
moderation and is reachable only from the Barber's verified profile, but still has an address and
a time zone, so booking, slots and the weekly schedule work as usual.
_Avoid_: Hidden place, private salon, shadow place

**Salon Owner**:
The User who owns a Salon. It is a link (`Salon.OwnerUserId`), not a role: a Salon has at most
one owner, the owner is always a Barber with a Barber Profile, and there is no fourth role.
A Salon with no owner was created by an administrator. The owner can edit the address and
contacts, manage the Salon's barbers (attach and detach other Barbers), but cannot activate,
hide or rename the Salon.
_Avoid_: Salon admin, shop owner role

**Salon Barber Composition**:
The set of Barber Salon links that belong to one Salon. The Salon Owner reads it, searches
candidates by name or email, attaches another Barber Profile (the first Salon of that profile
becomes primary) and detaches one. The owner's own link cannot be removed: it is created with
the Salon and keeps ownership working. The list includes unverified and disabled profiles so
the owner can remove them; public visibility still requires an active, verified profile.
_Avoid_: Salon staff, team, employees

**Salon Moderation Status**:
The state of a Salon before and after an administrator's review: Pending → Active | Rejected.
It is not IsActive (visibility): the Salon is publicly visible only when it is both active and
IsActive. Salons created by an administrator start Active; a listed Salon created by its Barber
starts Pending. Rejected means the administrator declined it with a reason; the owner cannot
resubmit in this slice. An unlisted Salon never reaches this review: it is created Active with no
ReviewedAt, because it is not in the catalogue.
_Avoid_: Approval flag, publication status

**Barber Salon**:
The placement of one Barber at one Salon, together with that Barber's weekly schedule there and
whether it is his primary Salon.
_Avoid_: Workplace, employment

**Primary Salon**:
The one Barber Salon that represents the Barber by default. A Barber has at most one.

**Working Schedule**:
A Barber's weekly availability at one Barber Salon: one weekday with opening hours, or a day off.
_Avoid_: Opening hours, timetable

**Schedule Exception**:
One date on which a Barber Salon's weekly schedule does not apply: a day off or custom hours.
It belongs to one Barber Salon, unlike a Time Off. The code calls it `ScheduleOverride` because
CA1711 reserves the `Exception` suffix for error types.
_Avoid_: Override, special day, date override

**Time Off**:
A dated period during which a Barber does not work at all. It applies to the whole Barber Profile,
independent of the weekly schedule and of any Schedule Exception.
_Avoid_: Vacation, holiday, day off

## Catalogue

**Service Category**:
The coarse grouping of a service — haircut, beard, colouring, styling, hair treatment, other
(`ServiceCategory`). It belongs to a Specialization, not to a Hair Service: the Hair Service's
category is the category of its Specialization.
_Avoid_: Service type, section, group

**Hair Service**:
A service offered by the platform (haircut, beard trim, colouring …), with a default duration.
It belongs to exactly one Specialization; its Service Category is that Specialization's category.
_Avoid_: Service, procedure

**Barber Service**:
The price and duration at which one Barber offers one Hair Service.
_Avoid_: Price list entry, offering

**Specialization**:
A skill label from the platform's directory (fade master, beard master …) with exactly one
Service Category. The category can be changed at any time; the Hair Services of the
Specialization follow it.
_Avoid_: Skill, tag, category

**Barber Specialization**:
The fact that one Barber has one Specialization.
_Avoid_: Skill assignment

**Portfolio Photo**:
A published photograph of a Barber's work, with a sort order.
_Avoid_: Work sample, gallery item

## Booking and reputation

**Booking**:
One Customer's reservation of one Barber Service at one Salon for one time slot. Its life cycle
is Pending → Confirmed → Completed | Cancelled | No-Show.
_Avoid_: Appointment, order, reservation

**Cancellation Reason**:
The short explanation a Barber must give when cancelling a Booking. It is stored on the Booking,
shown to the Customer in the visit history, and is not the Barber's private note.
_Avoid_: Comment, excuse, barber note

**No-Show**:
A confirmed Booking where the Customer never arrived.
_Avoid_: Missed appointment

**Idempotency Key**:
A client-supplied string that makes a repeated Booking request return the original Booking instead
of creating a second one.
_Avoid_: Request id, dedupe key

**Review**:
A Customer's rating and comment about one Booking. It always belongs to a Booking, and its Barber
is derived from that Booking.
_Avoid_: Feedback, comment

**Rating**:
A number on the 1.00–5.00 scale, for both a Review (`1..5`) and a Barber Profile's average.
A Barber Profile with no reviews has no Rating at all (not zero).
_Avoid_: Score, stars, points

**Reviews Count**:
How many published Reviews the average Rating was computed from. Zero means there is no Rating.

**Favorite Barber**:
The fact that one User marked one Barber Profile as a favourite.
_Avoid_: Bookmark, saved barber

## Support

**Support Request**:
A User's request to support (обращение в поддержку) with one chosen topic and the conversation it
carries. A User has at most one active request and keeps the closed ones in history. The client
interface calls the page «Поддержка» and the conversation «чат с поддержкой»; the admin section
is «Обращения». Not a Barber Request, and not a personal message.
_Avoid_: Ticket, chat (as a domain term)

**Support Message**:
One message in a Support Request (сообщение поддержки), written by the User who owns the request
or by a Support Operator. Messages are never edited or deleted.
_Avoid_: Notification, audit entry

**Support Operator**:
An Admin (оператор поддержки) who reads and answers Support Requests in the support queue. It is
not a UserRole and not a separate account: any Admin may act as one under their own account.
_Avoid_: Support role, support user, support agent

**Support Topic**:
What a Support Request is about (тема обращения) — Booking, Payment, Account or Other. The
User chooses it when the request is created and it does not change afterwards. Not a Service
Category.
_Avoid_: Support category, ticket type

## Words on the screen

The interface speaks Russian and English; the Russian source string is the key of the English
translation, and the English catalogue uses the same words. These are the words a Customer reads,
not the names in the code.

**Мастер / Professional**:
The umbrella word for the person a Customer books — a barber, a hairdresser or a colourist. The
Russian interface says «мастер» and its request entry «Стать мастером»; the English one says
“professional”, never “barber” for the category and never “master”. The domain keeps `Barber` for
the role and the entity.
_Avoid_: Специалист, бьюти-мастер, стилист, профи (as the umbrella word)

**Барбер, Парикмахер, Колорист**:
Trades, not the category: each names what a Мастер does, and the interface shows the trade as a
specialization of the person — on the card, in the filters and on the request page.
_Avoid_: Using a trade in place of the umbrella word
