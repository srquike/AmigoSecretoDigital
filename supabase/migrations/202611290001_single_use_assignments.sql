-- Replace phrase-protected, full draws with private assignment links consumed once.
-- Existing assignments are retained; newly assigned recipients are allocated atomically.

drop function if exists public.register_participant(text, text, smallint, text, text);
drop function if exists public.reveal_assignment(text, text);
drop function if exists public.draw_exchange(uuid);
drop function if exists public.get_admin_assignments(uuid);
drop function if exists public.create_reveal_link(uuid, uuid, text);
drop function if exists public.list_admin_participants(uuid);

alter table public.participants drop column if exists private_phrase_hash;
alter table public.reveal_links add column if not exists used_at timestamptz;

-- Old reveal tokens were protected by participant phrases; revoke them before the phrase is removed.
update public.reveal_links set revoked_at = coalesce(revoked_at, now());

create or replace function public.register_participant(
    p_invitation_token text,
    p_display_name text,
    p_age smallint,
    p_sex text
)
returns table (participant_id uuid, participant_exchange_id uuid, participant_registered_at timestamptz)
language plpgsql
security definer
set search_path = public, extensions, pg_temp
as $$
declare
    v_exchange public.exchanges%rowtype;
    v_count integer;
    v_participant_id uuid;
begin
    if char_length(btrim(coalesce(p_display_name, ''))) not between 1 and 60
        or p_age not between 1 and 120
        or p_sex not in ('NotSpecified', 'Female', 'Male', 'Other') then
        raise exception 'Invalid participant details.' using errcode = '22023';
    end if;

    select e.* into v_exchange
    from public.exchanges e
    where e.invitation_token_hash = encode(digest(convert_to(coalesce(p_invitation_token, ''), 'UTF8'), 'sha256'), 'hex')
      and e.invitation_expires_at > now()
    for update;

    if not found or v_exchange.status <> 'RegistrationOpen' then
        raise exception 'Invitation is unavailable.' using errcode = 'P0001';
    end if;

    select count(*) into v_count from public.participants p where p.exchange_id = v_exchange.id;
    if v_count >= 100 then
        raise exception 'Exchange reached the maximum participant count.' using errcode = 'P0001';
    end if;

    if exists (
        select 1 from public.participants p
        where p.exchange_id = v_exchange.id and p.normalized_name = lower(btrim(p_display_name))
    ) then
        raise exception 'Participant name already registered.' using errcode = '23505';
    end if;

    insert into public.participants (exchange_id, display_name, age, sex)
    values (v_exchange.id, btrim(p_display_name), p_age, p_sex)
    returning id into v_participant_id;

    return query select p.id, p.exchange_id, p.registered_at
    from public.participants p where p.id = v_participant_id;
end;
$$;

create or replace function public.list_admin_participants(p_exchange_id uuid)
returns table (
    participant_id uuid,
    participant_exchange_id uuid,
    display_name text,
    registered_at timestamptz,
    is_assigned boolean,
    has_active_assignment_link boolean
)
language sql
stable
security definer
set search_path = public, pg_temp
as $$
    select p.id, p.exchange_id, p.display_name, p.registered_at,
           exists (select 1 from public.assignments a where a.exchange_id = p.exchange_id and a.giver_id = p.id),
           exists (
               select 1 from public.reveal_links l
               where l.exchange_id = p.exchange_id and l.participant_id = p.id
                 and l.revoked_at is null and l.used_at is null and l.expires_at > now()
           )
    from public.participants p
    join public.exchanges e on e.id = p.exchange_id
    where p.exchange_id = p_exchange_id and e.owner_id = auth.uid()
    order by p.registered_at;
$$;

create or replace function public.create_assignment_link(
    p_exchange_id uuid,
    p_participant_id uuid,
    p_token_hash text
)
returns void
language plpgsql
security definer
set search_path = public, pg_temp
as $$
begin
    if auth.uid() is null or p_token_hash is null or p_token_hash !~ '^[0-9a-f]{64}$' then
        raise exception 'Invalid assignment link.' using errcode = '22023';
    end if;

    perform 1 from public.exchanges e
    where e.id = p_exchange_id and e.owner_id = auth.uid()
      and e.status in ('ReadyForDraw', 'Drawn')
    for update;
    if not found or not exists (
        select 1 from public.participants p
        where p.exchange_id = p_exchange_id and p.id = p_participant_id
    ) then
        raise exception 'Assignment is unavailable.' using errcode = 'P0001';
    end if;

    update public.reveal_links
    set revoked_at = now()
    where exchange_id = p_exchange_id and participant_id = p_participant_id
      and revoked_at is null and used_at is null;

    insert into public.reveal_links(exchange_id, participant_id, token_hash, expires_at)
    values (p_exchange_id, p_participant_id, p_token_hash, now() + interval '90 days');
end;
$$;

create or replace function public.assign_and_reveal(p_assignment_token text)
returns table (recipient_name text)
language plpgsql
security definer
set search_path = public, extensions, pg_temp
as $$
declare
    v_link public.reveal_links%rowtype;
    v_exchange public.exchanges%rowtype;
    v_recipient_id uuid;
    v_recipient_name text;
    v_candidate_id uuid;
    v_last_giver_id uuid;
    v_last_recipient_id uuid;
    v_remaining_givers integer;
    v_assignment_count integer;
    v_participant_count integer;
begin
    select l.* into v_link
    from public.reveal_links l
    where l.token_hash = encode(digest(convert_to(coalesce(p_assignment_token, ''), 'UTF8'), 'sha256'), 'hex')
      and l.revoked_at is null and l.used_at is null and l.expires_at > now();

    if not found then
        return;
    end if;

    select e.* into v_exchange from public.exchanges e
    where e.id = v_link.exchange_id and e.status in ('ReadyForDraw', 'Drawn')
    for update;
    if not found then
        return;
    end if;

    select l.* into v_link from public.reveal_links l
    where l.id = v_link.id and l.revoked_at is null and l.used_at is null and l.expires_at > now()
    for update;
    if not found then
        return;
    end if;

    select a.recipient_id into v_recipient_id
    from public.assignments a
    where a.exchange_id = v_link.exchange_id and a.giver_id = v_link.participant_id;

    if v_recipient_id is null then
        select count(*) into v_participant_count from public.participants p where p.exchange_id = v_link.exchange_id;
        select count(*) into v_remaining_givers
        from public.participants p
        where p.exchange_id = v_link.exchange_id
          and not exists (select 1 from public.assignments a where a.exchange_id = p.exchange_id and a.giver_id = p.id);

        if v_participant_count < 3 or v_remaining_givers = 0 then
            return;
        end if;

        for v_candidate_id in
            select p.id
            from public.participants p
            where p.exchange_id = v_link.exchange_id
              and p.id <> v_link.participant_id
              and not exists (
                  select 1 from public.assignments a
                  where a.exchange_id = p.exchange_id and a.recipient_id = p.id
              )
            order by random()
        loop
            if v_remaining_givers = 2 then
                select p.id into v_last_giver_id
                from public.participants p
                where p.exchange_id = v_link.exchange_id and p.id <> v_link.participant_id
                  and not exists (
                      select 1 from public.assignments a
                      where a.exchange_id = p.exchange_id and a.giver_id = p.id
                  );
                select p.id into v_last_recipient_id
                from public.participants p
                where p.exchange_id = v_link.exchange_id and p.id <> v_candidate_id
                  and not exists (
                      select 1 from public.assignments a
                      where a.exchange_id = p.exchange_id and a.recipient_id = p.id
                  );
                if v_last_giver_id = v_last_recipient_id then
                    continue;
                end if;
            end if;
            v_recipient_id := v_candidate_id;
            exit;
        end loop;

        if v_recipient_id is null then
            raise exception 'No valid assignment is available.' using errcode = 'P0001';
        end if;

        insert into public.assignments(exchange_id, giver_id, recipient_id)
        values (v_link.exchange_id, v_link.participant_id, v_recipient_id);
    end if;

    select p.display_name into v_recipient_name
    from public.participants p
    where p.exchange_id = v_link.exchange_id and p.id = v_recipient_id;
    if v_recipient_name is null then
        raise exception 'Assignment is unavailable.' using errcode = 'P0001';
    end if;

    update public.reveal_links set used_at = now() where id = v_link.id;

    select count(*) into v_assignment_count
    from public.assignments a where a.exchange_id = v_link.exchange_id;
    if v_assignment_count = v_participant_count or (v_participant_count is null and v_assignment_count = (
        select count(*) from public.participants p where p.exchange_id = v_link.exchange_id
    )) then
        update public.exchanges set status = 'Drawn' where id = v_link.exchange_id;
    end if;

    return query select v_recipient_name;
end;
$$;

revoke all on function public.register_participant(text, text, smallint, text) from public;
revoke all on function public.list_admin_participants(uuid) from public;
revoke all on function public.create_assignment_link(uuid, uuid, text) from public;
revoke all on function public.assign_and_reveal(text) from public;
grant execute on function public.register_participant(text, text, smallint, text) to anon, authenticated;
grant execute on function public.list_admin_participants(uuid) to authenticated;
grant execute on function public.create_assignment_link(uuid, uuid, text) to authenticated;
grant execute on function public.assign_and_reveal(text) to anon, authenticated;
