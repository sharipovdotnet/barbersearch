using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BarberSearch.Infrastructure.Postgresql.Migrations
{
    /// <inheritdoc />
    public partial class ConvertEnumColumnsToNames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_working_schedules_day_of_week",
                table: "working_schedules");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_avatar_moderation_status",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_role",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_specializations_category",
                table: "specializations");

            migrationBuilder.DropCheckConstraint(
                name: "ck_salons_kind",
                table: "salons");

            migrationBuilder.DropCheckConstraint(
                name: "ck_salons_listed_kind",
                table: "salons");

            migrationBuilder.DropCheckConstraint(
                name: "ck_salons_moderation_status",
                table: "salons");

            migrationBuilder.DropCheckConstraint(
                name: "ck_salons_type",
                table: "salons");

            migrationBuilder.DropCheckConstraint(
                name: "ck_salon_working_hours_day_of_week",
                table: "salon_working_hours");

            migrationBuilder.DropIndex(
                name: "ix_push_notifications_dispatch",
                table: "push_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_push_notifications_delivery",
                table: "push_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_push_notifications_kind",
                table: "push_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_push_device_tokens_platform",
                table: "push_device_tokens");

            migrationBuilder.DropCheckConstraint(
                name: "ck_portfolio_photos_moderation_status",
                table: "portfolio_photos");

            migrationBuilder.DropIndex(
                name: "ix_bookings_barber_profile_id_start_at_active",
                table: "bookings");

            migrationBuilder.DropIndex(
                name: "ix_bookings_status_start_at",
                table: "bookings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bookings_status",
                table: "bookings");

            migrationBuilder.DropIndex(
                name: "ux_barber_requests_pending_user",
                table: "barber_requests");

            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_requests_status",
                table: "barber_requests");

            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_profiles_grade",
                table: "barber_profiles");

            migrationBuilder.DropIndex(
                name: "ix_barber_notifications_delivery",
                table: "barber_notifications");

            migrationBuilder.DropIndex(
                name: "ux_barber_notifications_digest",
                table: "barber_notifications");

            migrationBuilder.DropIndex(
                name: "ux_barber_notifications_upcoming",
                table: "barber_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_notifications_delivery",
                table: "barber_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_notifications_kind",
                table: "barber_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_notifications_shape",
                table: "barber_notifications");

            // EF Core не умеет выразить USING для смены типа: без него PostgreSQL
            // превратил бы 1 в '1'. Данные переписываются именами до AlterColumn,
            // который после этого становится no-op и выставляет новые default.
            migrationBuilder.Sql(
                """
                -- Exclusion-ограничение пересечения визитов EF не моделирует: оно живёт
                -- только в SQL, поэтому его предикат пересоздаётся вместе с типом колонки.
                ALTER TABLE bookings DROP CONSTRAINT ex_bookings_no_overlap;

                -- USING не принимает подзапрос, поэтому массивы переписывает временная
                -- функция: внутри неё ARRAY(SELECT ...) допустим.
                CREATE OR REPLACE FUNCTION barbersearch_languages_to_text(input_values integer[])
                RETURNS text[]
                LANGUAGE sql
                IMMUTABLE
                AS $function$
                    SELECT ARRAY(
                        SELECT CASE value
                            WHEN 1 THEN 'Ru'
                            WHEN 2 THEN 'En'
                            WHEN 3 THEN 'De'
                            WHEN 4 THEN 'Kg'
                            WHEN 5 THEN 'Tj'
                            WHEN 6 THEN 'Uz'
                        END
                        FROM unnest(input_values) AS item(value)
                    );
                $function$;

                CREATE OR REPLACE FUNCTION barbersearch_payment_methods_to_text(input_values integer[])
                RETURNS text[]
                LANGUAGE sql
                IMMUTABLE
                AS $function$
                    SELECT ARRAY(
                        SELECT CASE value
                            WHEN 1 THEN 'Cash'
                            WHEN 2 THEN 'Card'
                            WHEN 3 THEN 'DigitalWallet'
                            WHEN 4 THEN 'Sbp'
                            WHEN 5 THEN 'BankTransfer'
                        END
                        FROM unnest(input_values) AS item(value)
                    );
                $function$;

                ALTER TABLE working_schedules
                    ALTER COLUMN day_of_week TYPE text
                    USING CASE day_of_week
                        WHEN 0 THEN 'Sunday'
                        WHEN 1 THEN 'Monday'
                        WHEN 2 THEN 'Tuesday'
                        WHEN 3 THEN 'Wednesday'
                        WHEN 4 THEN 'Thursday'
                        WHEN 5 THEN 'Friday'
                        WHEN 6 THEN 'Saturday'
                    END;

                ALTER TABLE users
                    ALTER COLUMN role TYPE text
                    USING CASE role
                        WHEN 1 THEN 'Customer'
                        WHEN 2 THEN 'Barber'
                        WHEN 3 THEN 'Admin'
                    END;

                ALTER TABLE users ALTER COLUMN avatar_moderation_status DROP DEFAULT;
                ALTER TABLE users
                    ALTER COLUMN avatar_moderation_status TYPE text
                    USING CASE avatar_moderation_status
                        WHEN 1 THEN 'Pending'
                        WHEN 2 THEN 'Approved'
                        WHEN 3 THEN 'Rejected'
                    END;

                ALTER TABLE specializations ALTER COLUMN category DROP DEFAULT;
                ALTER TABLE specializations
                    ALTER COLUMN category TYPE text
                    USING CASE category
                        WHEN 1 THEN 'Haircut'
                        WHEN 2 THEN 'Beard'
                        WHEN 3 THEN 'Coloring'
                        WHEN 4 THEN 'Styling'
                        WHEN 5 THEN 'HairTreatment'
                        WHEN 99 THEN 'Other'
                    END;
                ALTER TABLE specializations ALTER COLUMN category SET DEFAULT 'Other';

                ALTER TABLE salons ALTER COLUMN type DROP DEFAULT;
                ALTER TABLE salons
                    ALTER COLUMN type TYPE text
                    USING CASE type
                        WHEN 1 THEN 'Barbershop'
                        WHEN 2 THEN 'HairdressingSalon'
                        WHEN 3 THEN 'ColorStudio'
                        WHEN 4 THEN 'BeautySalon'
                    END;

                ALTER TABLE salons ALTER COLUMN moderation_status DROP DEFAULT;
                ALTER TABLE salons
                    ALTER COLUMN moderation_status TYPE text
                    USING CASE moderation_status
                        WHEN 1 THEN 'Pending'
                        WHEN 2 THEN 'Active'
                        WHEN 3 THEN 'Rejected'
                    END;

                ALTER TABLE salons ALTER COLUMN kind DROP DEFAULT;
                ALTER TABLE salons
                    ALTER COLUMN kind TYPE text
                    USING CASE kind
                        WHEN 1 THEN 'Salon'
                        WHEN 2 THEN 'RentalStudio'
                        WHEN 3 THEN 'SoloStudio'
                        WHEN 4 THEN 'Home'
                        WHEN 5 THEN 'Mobile'
                    END;

                ALTER TABLE salon_working_hours
                    ALTER COLUMN day_of_week TYPE text
                    USING CASE day_of_week
                        WHEN 0 THEN 'Sunday'
                        WHEN 1 THEN 'Monday'
                        WHEN 2 THEN 'Tuesday'
                        WHEN 3 THEN 'Wednesday'
                        WHEN 4 THEN 'Thursday'
                        WHEN 5 THEN 'Friday'
                        WHEN 6 THEN 'Saturday'
                    END;

                ALTER TABLE push_notifications
                    ALTER COLUMN kind TYPE text
                    USING CASE kind
                        WHEN 1 THEN 'Reminder'
                        WHEN 2 THEN 'BookingCreatedByCustomer'
                        WHEN 3 THEN 'BookingCreatedByBarber'
                        WHEN 4 THEN 'BookingConfirmed'
                        WHEN 5 THEN 'BookingCancelledByBarber'
                        WHEN 6 THEN 'BookingRescheduledByBarber'
                        WHEN 7 THEN 'BookingCancelledByCustomer'
                        WHEN 8 THEN 'BookingRescheduledByCustomer'
                        WHEN 9 THEN 'BarberBookingCreated'
                        WHEN 10 THEN 'BarberBookingCancelled'
                    END;

                ALTER TABLE push_notifications
                    ALTER COLUMN delivery TYPE text
                    USING CASE delivery
                        WHEN 0 THEN 'Pending'
                        WHEN 1 THEN 'Sent'
                        WHEN 2 THEN 'Skipped'
                        WHEN 3 THEN 'Failed'
                    END;

                ALTER TABLE push_device_tokens
                    ALTER COLUMN platform TYPE text
                    USING CASE platform
                        WHEN 1 THEN 'Android'
                        WHEN 2 THEN 'Ios'
                    END;

                ALTER TABLE portfolio_photos ALTER COLUMN moderation_status DROP DEFAULT;
                ALTER TABLE portfolio_photos
                    ALTER COLUMN moderation_status TYPE text
                    USING CASE moderation_status
                        WHEN 1 THEN 'Pending'
                        WHEN 2 THEN 'Approved'
                        WHEN 3 THEN 'Rejected'
                    END;

                ALTER TABLE bookings
                    ALTER COLUMN status TYPE text
                    USING CASE status
                        WHEN 1 THEN 'Pending'
                        WHEN 2 THEN 'Confirmed'
                        WHEN 3 THEN 'Cancelled'
                        WHEN 4 THEN 'Completed'
                        WHEN 5 THEN 'NoShow'
                    END;

                ALTER TABLE barber_requests
                    ALTER COLUMN status TYPE text
                    USING CASE status
                        WHEN 1 THEN 'Pending'
                        WHEN 2 THEN 'Approved'
                        WHEN 3 THEN 'Rejected'
                    END;

                ALTER TABLE barber_profiles
                    ALTER COLUMN payment_methods TYPE text[]
                    USING barbersearch_payment_methods_to_text(payment_methods);

                ALTER TABLE barber_profiles
                    ALTER COLUMN languages TYPE text[]
                    USING barbersearch_languages_to_text(languages);

                ALTER TABLE barber_profiles
                    ALTER COLUMN grade TYPE text
                    USING CASE grade
                        WHEN 0 THEN 'None'
                        WHEN 1 THEN 'Intern'
                        WHEN 2 THEN 'JuniorBarber'
                        WHEN 3 THEN 'MiddleBarber'
                        WHEN 4 THEN 'SeniorBarber'
                        WHEN 5 THEN 'ArtDirector'
                        WHEN 6 THEN 'BarberSchoolTrainer'
                        WHEN 7 THEN 'Manager'
                        WHEN 8 THEN 'CompetitionBarber'
                        WHEN 9 THEN 'BrandAmbassador'
                        WHEN 10 THEN 'BarbershopOwner'
                    END;

                ALTER TABLE barber_notifications
                    ALTER COLUMN kind TYPE text
                    USING CASE kind
                        WHEN 1 THEN 'Upcoming'
                        WHEN 2 THEN 'Digest'
                    END;

                ALTER TABLE barber_notifications
                    ALTER COLUMN delivery TYPE text
                    USING CASE delivery
                        WHEN 0 THEN 'Pending'
                        WHEN 1 THEN 'Sent'
                        WHEN 2 THEN 'Skipped'
                        WHEN 3 THEN 'Failed'
                    END;

                DROP FUNCTION barbersearch_languages_to_text(integer[]);
                DROP FUNCTION barbersearch_payment_methods_to_text(integer[]);

                ALTER TABLE bookings ADD CONSTRAINT ex_bookings_no_overlap
                    EXCLUDE USING gist (
                        barber_profile_id WITH =,
                        tstzrange(start_at, end_at) WITH &&)
                    WHERE (status IN ('Pending', 'Confirmed'));
                """);

            migrationBuilder.AlterColumn<string>(
                name: "day_of_week",
                table: "working_schedules",
                type: "text",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AlterColumn<string>(
                name: "role",
                table: "users",
                type: "text",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AlterColumn<string>(
                name: "avatar_moderation_status",
                table: "users",
                type: "text",
                nullable: false,
                defaultValue: "Approved",
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)2);

            migrationBuilder.AlterColumn<string>(
                name: "category",
                table: "specializations",
                type: "text",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AlterColumn<string>(
                name: "type",
                table: "salons",
                type: "text",
                nullable: false,
                defaultValue: "Barbershop",
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)1);

            migrationBuilder.AlterColumn<string>(
                name: "moderation_status",
                table: "salons",
                type: "text",
                nullable: false,
                defaultValue: "Active",
                oldClrType: typeof(int),
                oldType: "integer",
                oldDefaultValue: 2);

            migrationBuilder.AlterColumn<string>(
                name: "kind",
                table: "salons",
                type: "text",
                nullable: false,
                defaultValue: "Salon",
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)1);

            migrationBuilder.AlterColumn<string>(
                name: "day_of_week",
                table: "salon_working_hours",
                type: "text",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AlterColumn<string>(
                name: "kind",
                table: "push_notifications",
                type: "text",
                nullable: false,
                oldClrType: typeof(short),
                oldType: "smallint");

            migrationBuilder.AlterColumn<string>(
                name: "delivery",
                table: "push_notifications",
                type: "text",
                nullable: false,
                oldClrType: typeof(short),
                oldType: "smallint");

            migrationBuilder.AlterColumn<string>(
                name: "platform",
                table: "push_device_tokens",
                type: "text",
                nullable: false,
                oldClrType: typeof(short),
                oldType: "smallint");

            migrationBuilder.AlterColumn<string>(
                name: "moderation_status",
                table: "portfolio_photos",
                type: "text",
                nullable: false,
                defaultValue: "Approved",
                oldClrType: typeof(short),
                oldType: "smallint",
                oldDefaultValue: (short)2);

            migrationBuilder.AlterColumn<string>(
                name: "status",
                table: "bookings",
                type: "text",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AlterColumn<string>(
                name: "status",
                table: "barber_requests",
                type: "text",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AlterColumn<string[]>(
                name: "payment_methods",
                table: "barber_profiles",
                type: "text[]",
                nullable: false,
                oldClrType: typeof(int[]),
                oldType: "integer[]");

            migrationBuilder.AlterColumn<string[]>(
                name: "languages",
                table: "barber_profiles",
                type: "text[]",
                nullable: false,
                oldClrType: typeof(int[]),
                oldType: "integer[]");

            migrationBuilder.AlterColumn<string>(
                name: "grade",
                table: "barber_profiles",
                type: "text",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AlterColumn<string>(
                name: "kind",
                table: "barber_notifications",
                type: "text",
                nullable: false,
                oldClrType: typeof(short),
                oldType: "smallint");

            migrationBuilder.AlterColumn<string>(
                name: "delivery",
                table: "barber_notifications",
                type: "text",
                nullable: false,
                oldClrType: typeof(short),
                oldType: "smallint");

            migrationBuilder.AddCheckConstraint(
                name: "ck_working_schedules_day_of_week",
                table: "working_schedules",
                sql: "day_of_week IN ('Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_avatar_moderation_status",
                table: "users",
                sql: "avatar_moderation_status IN ('Pending', 'Approved', 'Rejected')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_role",
                table: "users",
                sql: "role IN ('Customer', 'Barber', 'Admin')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_specializations_category",
                table: "specializations",
                sql: "category IN ('Haircut', 'Beard', 'Coloring', 'Styling', 'HairTreatment', 'Other')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_salons_kind",
                table: "salons",
                sql: "kind IN ('Salon', 'RentalStudio', 'SoloStudio', 'Home', 'Mobile')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_salons_listed_kind",
                table: "salons",
                sql: "NOT is_listed OR kind IN ('Salon', 'RentalStudio', 'SoloStudio')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_salons_moderation_status",
                table: "salons",
                sql: "moderation_status IN ('Pending', 'Active', 'Rejected')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_salons_type",
                table: "salons",
                sql: "type IN ('Barbershop', 'HairdressingSalon', 'ColorStudio', 'BeautySalon')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_salon_working_hours_day_of_week",
                table: "salon_working_hours",
                sql: "day_of_week IN ('Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday')");

            migrationBuilder.CreateIndex(
                name: "ix_push_notifications_dispatch",
                table: "push_notifications",
                column: "created_at",
                filter: "delivery = 'Pending' AND delivery_attempts < 5");

            migrationBuilder.AddCheckConstraint(
                name: "ck_push_notifications_delivery",
                table: "push_notifications",
                sql: "delivery IN ('Pending', 'Sent', 'Skipped', 'Failed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_push_notifications_kind",
                table: "push_notifications",
                sql: "kind IN ('Reminder', 'BookingCreatedByCustomer', 'BookingCreatedByBarber', 'BookingConfirmed', 'BookingCancelledByBarber', 'BookingRescheduledByBarber', 'BookingCancelledByCustomer', 'BookingRescheduledByCustomer', 'BarberBookingCreated', 'BarberBookingCancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_push_device_tokens_platform",
                table: "push_device_tokens",
                sql: "platform IN ('Android', 'Ios')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_portfolio_photos_moderation_status",
                table: "portfolio_photos",
                sql: "moderation_status IN ('Pending', 'Approved', 'Rejected')");

            migrationBuilder.CreateIndex(
                name: "ix_bookings_barber_profile_id_start_at_active",
                table: "bookings",
                columns: new[] { "barber_profile_id", "start_at" },
                filter: "status IN ('Pending', 'Confirmed')");

            migrationBuilder.CreateIndex(
                name: "ix_bookings_status_start_at",
                table: "bookings",
                columns: new[] { "status", "start_at" },
                filter: "status IN ('Pending', 'Confirmed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bookings_status",
                table: "bookings",
                sql: "status IN ('Pending', 'Confirmed', 'Cancelled', 'Completed', 'NoShow')");

            migrationBuilder.CreateIndex(
                name: "ux_barber_requests_pending_user",
                table: "barber_requests",
                column: "user_id",
                unique: true,
                filter: "status = 'Pending'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_requests_status",
                table: "barber_requests",
                sql: "status IN ('Pending', 'Approved', 'Rejected')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_profiles_grade",
                table: "barber_profiles",
                sql: "grade IN ('None', 'Intern', 'JuniorBarber', 'MiddleBarber', 'SeniorBarber', 'ArtDirector', 'BarberSchoolTrainer', 'Manager', 'CompetitionBarber', 'BrandAmbassador', 'BarbershopOwner')");

            migrationBuilder.CreateIndex(
                name: "ix_barber_notifications_delivery",
                table: "barber_notifications",
                columns: new[] { "next_attempt_at", "created_at" },
                filter: "delivery IN ('Pending', 'Failed')");

            migrationBuilder.CreateIndex(
                name: "ux_barber_notifications_digest",
                table: "barber_notifications",
                columns: new[] { "user_id", "digest_local_date" },
                unique: true,
                filter: "kind = 'Digest'");

            migrationBuilder.CreateIndex(
                name: "ux_barber_notifications_upcoming",
                table: "barber_notifications",
                column: "booking_id",
                unique: true,
                filter: "kind = 'Upcoming'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_notifications_delivery",
                table: "barber_notifications",
                sql: "delivery IN ('Pending', 'Sent', 'Skipped', 'Failed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_notifications_kind",
                table: "barber_notifications",
                sql: "kind IN ('Upcoming', 'Digest')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_notifications_shape",
                table: "barber_notifications",
                sql: "(kind = 'Upcoming' AND booking_id IS NOT NULL AND start_at IS NOT NULL)\nOR (kind = 'Digest' AND bookings_count IS NOT NULL AND digest_local_date IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_working_schedules_day_of_week",
                table: "working_schedules");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_avatar_moderation_status",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_role",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_specializations_category",
                table: "specializations");

            migrationBuilder.DropCheckConstraint(
                name: "ck_salons_kind",
                table: "salons");

            migrationBuilder.DropCheckConstraint(
                name: "ck_salons_listed_kind",
                table: "salons");

            migrationBuilder.DropCheckConstraint(
                name: "ck_salons_moderation_status",
                table: "salons");

            migrationBuilder.DropCheckConstraint(
                name: "ck_salons_type",
                table: "salons");

            migrationBuilder.DropCheckConstraint(
                name: "ck_salon_working_hours_day_of_week",
                table: "salon_working_hours");

            migrationBuilder.DropIndex(
                name: "ix_push_notifications_dispatch",
                table: "push_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_push_notifications_delivery",
                table: "push_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_push_notifications_kind",
                table: "push_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_push_device_tokens_platform",
                table: "push_device_tokens");

            migrationBuilder.DropCheckConstraint(
                name: "ck_portfolio_photos_moderation_status",
                table: "portfolio_photos");

            migrationBuilder.DropIndex(
                name: "ix_bookings_barber_profile_id_start_at_active",
                table: "bookings");

            migrationBuilder.DropIndex(
                name: "ix_bookings_status_start_at",
                table: "bookings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bookings_status",
                table: "bookings");

            migrationBuilder.DropIndex(
                name: "ux_barber_requests_pending_user",
                table: "barber_requests");

            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_requests_status",
                table: "barber_requests");

            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_profiles_grade",
                table: "barber_profiles");

            migrationBuilder.DropIndex(
                name: "ix_barber_notifications_delivery",
                table: "barber_notifications");

            migrationBuilder.DropIndex(
                name: "ux_barber_notifications_digest",
                table: "barber_notifications");

            migrationBuilder.DropIndex(
                name: "ux_barber_notifications_upcoming",
                table: "barber_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_notifications_delivery",
                table: "barber_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_notifications_kind",
                table: "barber_notifications");

            migrationBuilder.DropCheckConstraint(
                name: "ck_barber_notifications_shape",
                table: "barber_notifications");

            // Обратное преобразование: имена возвращаются в числовые значения тех же
            // enum'ов. AlterColumn<int>/<short> ниже выполняется уже поверх чисел.
            migrationBuilder.Sql(
                """
                ALTER TABLE working_schedules
                    ALTER COLUMN day_of_week TYPE integer
                    USING CASE day_of_week
                        WHEN 'Sunday' THEN 0
                        WHEN 'Monday' THEN 1
                        WHEN 'Tuesday' THEN 2
                        WHEN 'Wednesday' THEN 3
                        WHEN 'Thursday' THEN 4
                        WHEN 'Friday' THEN 5
                        WHEN 'Saturday' THEN 6
                    END;

                ALTER TABLE users
                    ALTER COLUMN role TYPE integer
                    USING CASE role
                        WHEN 'Customer' THEN 1
                        WHEN 'Barber' THEN 2
                        WHEN 'Admin' THEN 3
                    END;

                ALTER TABLE users ALTER COLUMN avatar_moderation_status DROP DEFAULT;
                ALTER TABLE users
                    ALTER COLUMN avatar_moderation_status TYPE smallint
                    USING (CASE avatar_moderation_status
                        WHEN 'Pending' THEN 1
                        WHEN 'Approved' THEN 2
                        WHEN 'Rejected' THEN 3
                    END)::smallint;

                ALTER TABLE specializations ALTER COLUMN category DROP DEFAULT;
                ALTER TABLE specializations
                    ALTER COLUMN category TYPE integer
                    USING CASE category
                        WHEN 'Haircut' THEN 1
                        WHEN 'Beard' THEN 2
                        WHEN 'Coloring' THEN 3
                        WHEN 'Styling' THEN 4
                        WHEN 'HairTreatment' THEN 5
                        WHEN 'Other' THEN 99
                    END;
                ALTER TABLE specializations ALTER COLUMN category SET DEFAULT 99;

                ALTER TABLE salons ALTER COLUMN type DROP DEFAULT;
                ALTER TABLE salons
                    ALTER COLUMN type TYPE smallint
                    USING (CASE type
                        WHEN 'Barbershop' THEN 1
                        WHEN 'HairdressingSalon' THEN 2
                        WHEN 'ColorStudio' THEN 3
                        WHEN 'BeautySalon' THEN 4
                    END)::smallint;

                ALTER TABLE salons ALTER COLUMN moderation_status DROP DEFAULT;
                ALTER TABLE salons
                    ALTER COLUMN moderation_status TYPE integer
                    USING CASE moderation_status
                        WHEN 'Pending' THEN 1
                        WHEN 'Active' THEN 2
                        WHEN 'Rejected' THEN 3
                    END;

                ALTER TABLE salons ALTER COLUMN kind DROP DEFAULT;
                ALTER TABLE salons
                    ALTER COLUMN kind TYPE smallint
                    USING (CASE kind
                        WHEN 'Salon' THEN 1
                        WHEN 'RentalStudio' THEN 2
                        WHEN 'SoloStudio' THEN 3
                        WHEN 'Home' THEN 4
                        WHEN 'Mobile' THEN 5
                    END)::smallint;

                ALTER TABLE salon_working_hours
                    ALTER COLUMN day_of_week TYPE integer
                    USING CASE day_of_week
                        WHEN 'Sunday' THEN 0
                        WHEN 'Monday' THEN 1
                        WHEN 'Tuesday' THEN 2
                        WHEN 'Wednesday' THEN 3
                        WHEN 'Thursday' THEN 4
                        WHEN 'Friday' THEN 5
                        WHEN 'Saturday' THEN 6
                    END;

                ALTER TABLE push_notifications
                    ALTER COLUMN kind TYPE smallint
                    USING (CASE kind
                        WHEN 'Reminder' THEN 1
                        WHEN 'BookingCreatedByCustomer' THEN 2
                        WHEN 'BookingCreatedByBarber' THEN 3
                        WHEN 'BookingConfirmed' THEN 4
                        WHEN 'BookingCancelledByBarber' THEN 5
                        WHEN 'BookingRescheduledByBarber' THEN 6
                        WHEN 'BookingCancelledByCustomer' THEN 7
                        WHEN 'BookingRescheduledByCustomer' THEN 8
                        WHEN 'BarberBookingCreated' THEN 9
                        WHEN 'BarberBookingCancelled' THEN 10
                    END)::smallint;

                ALTER TABLE push_notifications
                    ALTER COLUMN delivery TYPE smallint
                    USING (CASE delivery
                        WHEN 'Pending' THEN 0
                        WHEN 'Sent' THEN 1
                        WHEN 'Skipped' THEN 2
                        WHEN 'Failed' THEN 3
                    END)::smallint;

                ALTER TABLE push_device_tokens
                    ALTER COLUMN platform TYPE smallint
                    USING (CASE platform
                        WHEN 'Android' THEN 1
                        WHEN 'Ios' THEN 2
                    END)::smallint;

                ALTER TABLE portfolio_photos ALTER COLUMN moderation_status DROP DEFAULT;
                ALTER TABLE portfolio_photos
                    ALTER COLUMN moderation_status TYPE smallint
                    USING (CASE moderation_status
                        WHEN 'Pending' THEN 1
                        WHEN 'Approved' THEN 2
                        WHEN 'Rejected' THEN 3
                    END)::smallint;

                -- Exclusion-ограничение пересечения визитов EF не моделирует: пересоздаём
                -- его вручную, уже с числовым предикатом.
                ALTER TABLE bookings DROP CONSTRAINT ex_bookings_no_overlap;

                CREATE OR REPLACE FUNCTION barbersearch_languages_to_int(input_values text[])
                RETURNS integer[]
                LANGUAGE sql
                IMMUTABLE
                AS $function$
                    SELECT ARRAY(
                        SELECT CASE value
                            WHEN 'Ru' THEN 1
                            WHEN 'En' THEN 2
                            WHEN 'De' THEN 3
                            WHEN 'Kg' THEN 4
                            WHEN 'Tj' THEN 5
                            WHEN 'Uz' THEN 6
                        END
                        FROM unnest(input_values) AS item(value)
                    );
                $function$;

                CREATE OR REPLACE FUNCTION barbersearch_payment_methods_to_int(input_values text[])
                RETURNS integer[]
                LANGUAGE sql
                IMMUTABLE
                AS $function$
                    SELECT ARRAY(
                        SELECT CASE value
                            WHEN 'Cash' THEN 1
                            WHEN 'Card' THEN 2
                            WHEN 'DigitalWallet' THEN 3
                            WHEN 'Sbp' THEN 4
                            WHEN 'BankTransfer' THEN 5
                        END
                        FROM unnest(input_values) AS item(value)
                    );
                $function$;

                ALTER TABLE bookings
                    ALTER COLUMN status TYPE integer
                    USING CASE status
                        WHEN 'Pending' THEN 1
                        WHEN 'Confirmed' THEN 2
                        WHEN 'Cancelled' THEN 3
                        WHEN 'Completed' THEN 4
                        WHEN 'NoShow' THEN 5
                    END;

                ALTER TABLE barber_requests
                    ALTER COLUMN status TYPE integer
                    USING CASE status
                        WHEN 'Pending' THEN 1
                        WHEN 'Approved' THEN 2
                        WHEN 'Rejected' THEN 3
                    END;

                ALTER TABLE barber_profiles
                    ALTER COLUMN payment_methods TYPE integer[]
                    USING barbersearch_payment_methods_to_int(payment_methods);

                ALTER TABLE barber_profiles
                    ALTER COLUMN languages TYPE integer[]
                    USING barbersearch_languages_to_int(languages);

                ALTER TABLE barber_profiles
                    ALTER COLUMN grade TYPE integer
                    USING CASE grade
                        WHEN 'None' THEN 0
                        WHEN 'Intern' THEN 1
                        WHEN 'JuniorBarber' THEN 2
                        WHEN 'MiddleBarber' THEN 3
                        WHEN 'SeniorBarber' THEN 4
                        WHEN 'ArtDirector' THEN 5
                        WHEN 'BarberSchoolTrainer' THEN 6
                        WHEN 'Manager' THEN 7
                        WHEN 'CompetitionBarber' THEN 8
                        WHEN 'BrandAmbassador' THEN 9
                        WHEN 'BarbershopOwner' THEN 10
                    END;

                ALTER TABLE barber_notifications
                    ALTER COLUMN kind TYPE smallint
                    USING (CASE kind
                        WHEN 'Upcoming' THEN 1
                        WHEN 'Digest' THEN 2
                    END)::smallint;

                ALTER TABLE barber_notifications
                    ALTER COLUMN delivery TYPE smallint
                    USING (CASE delivery
                        WHEN 'Pending' THEN 0
                        WHEN 'Sent' THEN 1
                        WHEN 'Skipped' THEN 2
                        WHEN 'Failed' THEN 3
                    END)::smallint;

                DROP FUNCTION barbersearch_languages_to_int(text[]);
                DROP FUNCTION barbersearch_payment_methods_to_int(text[]);

                ALTER TABLE bookings ADD CONSTRAINT ex_bookings_no_overlap
                    EXCLUDE USING gist (
                        barber_profile_id WITH =,
                        tstzrange(start_at, end_at) WITH &&)
                    WHERE (status IN (1, 2));
                """);

            migrationBuilder.AlterColumn<int>(
                name: "day_of_week",
                table: "working_schedules",
                type: "integer",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<int>(
                name: "role",
                table: "users",
                type: "integer",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<short>(
                name: "avatar_moderation_status",
                table: "users",
                type: "smallint",
                nullable: false,
                defaultValue: (short)2,
                oldClrType: typeof(string),
                oldType: "text",
                oldDefaultValue: "Approved");

            migrationBuilder.AlterColumn<int>(
                name: "category",
                table: "specializations",
                type: "integer",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<short>(
                name: "type",
                table: "salons",
                type: "smallint",
                nullable: false,
                defaultValue: (short)1,
                oldClrType: typeof(string),
                oldType: "text",
                oldDefaultValue: "Barbershop");

            migrationBuilder.AlterColumn<int>(
                name: "moderation_status",
                table: "salons",
                type: "integer",
                nullable: false,
                defaultValue: 2,
                oldClrType: typeof(string),
                oldType: "text",
                oldDefaultValue: "Active");

            migrationBuilder.AlterColumn<short>(
                name: "kind",
                table: "salons",
                type: "smallint",
                nullable: false,
                defaultValue: (short)1,
                oldClrType: typeof(string),
                oldType: "text",
                oldDefaultValue: "Salon");

            migrationBuilder.AlterColumn<int>(
                name: "day_of_week",
                table: "salon_working_hours",
                type: "integer",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<short>(
                name: "kind",
                table: "push_notifications",
                type: "smallint",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<short>(
                name: "delivery",
                table: "push_notifications",
                type: "smallint",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<short>(
                name: "platform",
                table: "push_device_tokens",
                type: "smallint",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<short>(
                name: "moderation_status",
                table: "portfolio_photos",
                type: "smallint",
                nullable: false,
                defaultValue: (short)2,
                oldClrType: typeof(string),
                oldType: "text",
                oldDefaultValue: "Approved");

            migrationBuilder.AlterColumn<int>(
                name: "status",
                table: "bookings",
                type: "integer",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<int>(
                name: "status",
                table: "barber_requests",
                type: "integer",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<int[]>(
                name: "payment_methods",
                table: "barber_profiles",
                type: "integer[]",
                nullable: false,
                oldClrType: typeof(string[]),
                oldType: "text[]");

            migrationBuilder.AlterColumn<int[]>(
                name: "languages",
                table: "barber_profiles",
                type: "integer[]",
                nullable: false,
                oldClrType: typeof(string[]),
                oldType: "text[]");

            migrationBuilder.AlterColumn<int>(
                name: "grade",
                table: "barber_profiles",
                type: "integer",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<short>(
                name: "kind",
                table: "barber_notifications",
                type: "smallint",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<short>(
                name: "delivery",
                table: "barber_notifications",
                type: "smallint",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddCheckConstraint(
                name: "ck_working_schedules_day_of_week",
                table: "working_schedules",
                sql: "day_of_week BETWEEN 0 AND 6");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_avatar_moderation_status",
                table: "users",
                sql: "avatar_moderation_status IN (1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_role",
                table: "users",
                sql: "role IN (1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_specializations_category",
                table: "specializations",
                sql: "category IN (1, 2, 3, 4, 5, 99)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_salons_kind",
                table: "salons",
                sql: "kind IN (1, 2, 3, 4, 5)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_salons_listed_kind",
                table: "salons",
                sql: "NOT is_listed OR kind IN (1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_salons_moderation_status",
                table: "salons",
                sql: "moderation_status IN (1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_salons_type",
                table: "salons",
                sql: "type IN (1, 2, 3, 4)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_salon_working_hours_day_of_week",
                table: "salon_working_hours",
                sql: "day_of_week BETWEEN 0 AND 6");

            migrationBuilder.CreateIndex(
                name: "ix_push_notifications_dispatch",
                table: "push_notifications",
                column: "created_at",
                filter: "delivery = 0 AND delivery_attempts < 5");

            migrationBuilder.AddCheckConstraint(
                name: "ck_push_notifications_delivery",
                table: "push_notifications",
                sql: "delivery IN (0, 1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_push_notifications_kind",
                table: "push_notifications",
                sql: "kind IN (1, 2, 3, 4, 5, 6, 7, 8, 9, 10)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_push_device_tokens_platform",
                table: "push_device_tokens",
                sql: "platform IN (1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_portfolio_photos_moderation_status",
                table: "portfolio_photos",
                sql: "moderation_status IN (1, 2, 3)");

            migrationBuilder.CreateIndex(
                name: "ix_bookings_barber_profile_id_start_at_active",
                table: "bookings",
                columns: new[] { "barber_profile_id", "start_at" },
                filter: "status IN (1, 2)");

            migrationBuilder.CreateIndex(
                name: "ix_bookings_status_start_at",
                table: "bookings",
                columns: new[] { "status", "start_at" },
                filter: "status IN (1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bookings_status",
                table: "bookings",
                sql: "status IN (1, 2, 3, 4, 5)");

            migrationBuilder.CreateIndex(
                name: "ux_barber_requests_pending_user",
                table: "barber_requests",
                column: "user_id",
                unique: true,
                filter: "status = 1");

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_requests_status",
                table: "barber_requests",
                sql: "status IN (1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_profiles_grade",
                table: "barber_profiles",
                sql: "grade BETWEEN 0 AND 10");

            migrationBuilder.CreateIndex(
                name: "ix_barber_notifications_delivery",
                table: "barber_notifications",
                columns: new[] { "next_attempt_at", "created_at" },
                filter: "delivery IN (0, 3)");

            migrationBuilder.CreateIndex(
                name: "ux_barber_notifications_digest",
                table: "barber_notifications",
                columns: new[] { "user_id", "digest_local_date" },
                unique: true,
                filter: "kind = 2");

            migrationBuilder.CreateIndex(
                name: "ux_barber_notifications_upcoming",
                table: "barber_notifications",
                column: "booking_id",
                unique: true,
                filter: "kind = 1");

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_notifications_delivery",
                table: "barber_notifications",
                sql: "delivery IN (0, 1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_notifications_kind",
                table: "barber_notifications",
                sql: "kind IN (1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_barber_notifications_shape",
                table: "barber_notifications",
                sql: "(kind = 1 AND booking_id IS NOT NULL AND start_at IS NOT NULL)\nOR (kind = 2 AND bookings_count IS NOT NULL AND digest_local_date IS NOT NULL)");
        }
    }
}
