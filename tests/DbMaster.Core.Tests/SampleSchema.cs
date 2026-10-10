namespace DbMaster.Core.Tests;

public static class SampleSchema
{
    public static string Sql(string role) => Template.Replace("dbm_reader", role);

    private const string Template = """
create schema shop;
create type shop.order_status as enum ('new', 'paid', 'shipped');
create domain shop.email as text check (value ~ '@');
create type shop.money_pair as (amount numeric(12,2), currency char(3));
create sequence shop.invoice_seq start 1000 increment 5;
create table shop.customers (
    id bigint generated always as identity primary key,
    email shop.email not null unique,
    name text not null default 'anon',
    created_at timestamptz not null default now(),
    tags text[],
    meta jsonb
);
comment on table shop.customers is 'People who buy things';
comment on column shop.customers.email is 'Login email';
create table shop.orders (
    id serial primary key,
    customer_id bigint not null references shop.customers(id) on delete cascade,
    status shop.order_status not null default 'new',
    total numeric(12,2) check (total >= 0),
    total_x2 numeric generated always as (total * 2) stored,
    note text collate "C"
);
create index orders_customer_idx on shop.orders (customer_id) where status <> 'shipped';
create view shop.order_summary as select c.name, count(o.id) as orders from shop.customers c left join shop.orders o on o.customer_id = c.id group by c.name;
create materialized view shop.order_totals as select customer_id, sum(total) as total from shop.orders group by customer_id;
create function shop.touch() returns trigger language plpgsql as $$ begin new.note := coalesce(new.note, 'touched'); return new; end $$;
create trigger orders_touch before insert on shop.orders for each row execute function shop.touch();
create procedure shop.noop(a int) language sql as $$ select a $$;
create function shop.add(a int, b int default 1) returns int language sql immutable as $$ select a + b $$;
create table shop.events (id bigint, at date not null) partition by range (at);
create table shop.events_2026 partition of shop.events for values from ('2026-01-01') to ('2027-01-01');
alter table shop.customers enable row level security;
create policy own_rows on shop.customers for select using (true);
create role dbm_reader nologin;
grant usage on schema shop to dbm_reader;
grant select on shop.customers to dbm_reader;
""";
}
