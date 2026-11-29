-- First administrator bootstrap for the single-VPS deployment (runbook — backend/DEPLOY.md §5).
--
-- The API has no public "make me an admin" endpoint on purpose: an admin is created
-- out of band, once, by the owner. The order is fixed:
--   1. the stack is up and /health/ready answers 200;
--   2. the future admin registers through the normal API (role Customer = 1);
--   3. this script promotes exactly that account to Admin (role = 3);
--   4. the user signs in again (the security stamp rotated, so old sessions are dead).
--
-- Usage (psql runs inside the db container, so no password or port is exposed):
--   docker compose -f deploy/compose.prod.yml --env-file deploy/.env.production exec -T db \
--     psql -v ON_ERROR_STOP=1 \
--          -v admin_email='admin@barbersearch.example' \
--          -U barbersearch -d barbersearch \
--     < deploy/bootstrap-admin.sql
--
-- Idempotent: running it twice is safe. It prints NOTICE and changes nothing when the
-- account is missing or already an administrator; it fails loudly when the email is
-- ambiguous (more than one row, which the citext unique index should make impossible).
--
-- What it changes and why:
--   role = 3               — UserRole.Admin.
--   is_email_verified      — an admin must not be blocked by the verification flow, and
--                            the mailbox was chosen by the owner anyway.
--   security_stamp         — rotated to a new 32-hex value (same shape as
--                            User.NewSecurityStamp: Guid "N"). Old JWTs/cookies carry the
--                            old claim and stop validating.
--   failed_login_attempts,
--   lockout_end            — cleared; a lockout from earlier experiments must not keep the
--                            only administrator out.
--   updated_at             — set to now(), as every domain mutation does.
-- The SQL bypasses the domain layer, so the usual audit row is written explicitly at the
-- end (actor_user_id stays NULL: the owner acted from the database, not as an account).

\set ON_ERROR_STOP on

\if :{?admin_email}
\else
  DO $$
  BEGIN
    RAISE EXCEPTION 'admin_email is required: pass -v admin_email=admin@example.com';
  END
  $$;
\endif

-- psql variables are not visible inside DO blocks; hand the value over as a setting for
-- the duration of this session.
SELECT set_config('barbersearch.bootstrap_admin_email', btrim(:'admin_email'), false) AS email;

DO $$
DECLARE
  target_email   text := current_setting('barbersearch.bootstrap_admin_email');
  target_id      uuid;
  target_role    integer;
  target_verified boolean;
  matches        integer;
BEGIN
  IF target_email IS NULL OR target_email = '' THEN
    RAISE EXCEPTION 'admin_email must not be empty';
  END IF;

  SELECT count(*) INTO matches FROM users WHERE email = target_email::citext;

  IF matches = 0 THEN
    RAISE NOTICE 'No user with email %. Register it through the API first, then re-run this script.', target_email;
    RETURN;
  END IF;

  IF matches > 1 THEN
    RAISE EXCEPTION 'More than one user (% rows) has email %; fix the data before bootstrapping.', matches, target_email;
  END IF;

  SELECT id, role, is_email_verified
    INTO target_id, target_role, target_verified
    FROM users
   WHERE email = target_email::citext
     FOR UPDATE;

  IF target_id IS NULL THEN
    RAISE NOTICE 'The user with email % disappeared while this script was running; nothing changed.', target_email;
    RETURN;
  END IF;

  IF target_role = 3 AND target_verified THEN
    RAISE NOTICE 'User % (id %) is already an administrator; nothing changed.', target_email, target_id;
    RETURN;
  END IF;

  UPDATE users
     SET role                 = 3,
         is_email_verified    = true,
         security_stamp       = replace(gen_random_uuid()::text, '-', ''),
         failed_login_attempts = 0,
         lockout_end          = NULL,
         updated_at           = now()
   WHERE id = target_id;

  -- Same table the application writes from RepositoryBase.SaveChangesAsync. The payload
  -- follows the audit convention: camelCase, enum values are strings, no secrets.
  INSERT INTO audit_log (id, occurred_at, actor_user_id, action, entity_type, entity_id, payload)
  VALUES (
    gen_random_uuid(),
    now(),
    NULL,
    'user.updated',
    'user',
    target_id,
    jsonb_build_object(
      'source', 'bootstrap-admin.sql',
      'changes', jsonb_build_object(
        'role', jsonb_build_object('from', target_role::text, 'to', '3'),
        'isEmailVerified', jsonb_build_object('from', target_verified, 'to', true)
      )
    )
  );

  RAISE NOTICE 'User % (id %) promoted to administrator; role % -> 3, email verified, security stamp rotated. Sign in again.', target_email, target_id, target_role;
END
$$;

-- Read back the result so the operator sees what is actually stored.
SELECT id, email, role, is_email_verified, updated_at
  FROM users
 WHERE email = btrim(:'admin_email')::citext;
