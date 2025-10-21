create extension if not exists "uuid-ossp";

create table if not exists sucursal (
  id uuid primary key default uuid_generate_v4(),
  codigo text unique not null,
  nombre text not null,
  activa boolean not null default true
);

create table if not exists sistema (
  id uuid primary key default uuid_generate_v4(),
  nombre text unique not null
);

create table if not exists tipo_documento (
  id uuid primary key default uuid_generate_v4(),
  sistema_id uuid references sistema(id) on delete cascade,
  nombre text not null,
  codigo text not null,
  unique (sistema_id, codigo)
);

create table if not exists esquema (
  id uuid primary key default uuid_generate_v4(),
  sistema_id uuid references sistema(id) on delete cascade,
  tipo_documento_id uuid references tipo_documento(id) on delete cascade,
  version text not null,
  json_def jsonb not null
);

create table if not exists archivo (
  id uuid primary key default uuid_generate_v4(),
  sucursal_id uuid references sucursal(id) on delete set null,
  sistema_id uuid references sistema(id) on delete set null,
  tipo_documento_id uuid references tipo_documento(id) on delete set null,
  nombre_original text not null,
  s3_key text not null,
  tamano_bytes bigint,
  fecha_subida timestamptz not null default now()
);

create table if not exists lote_unificacion (
  id uuid primary key default uuid_generate_v4(),
  sistema_id uuid references sistema(id),
  tipo_documento_id uuid references tipo_documento(id),
  esquema_id uuid references esquema(id),
  fecha_solicitud timestamptz not null default now(),
  estado text not null default 'queued'
);

create table if not exists lote_archivo (
  lote_id uuid references lote_unificacion(id) on delete cascade,
  archivo_id uuid references archivo(id) on delete cascade,
  primary key (lote_id, archivo_id)
);

create table if not exists salida (
  id uuid primary key default uuid_generate_v4(),
  lote_id uuid references lote_unificacion(id) on delete cascade,
  s3_key text not null,
  fecha_generacion timestamptz not null default now()
);

insert into sistema (nombre) values ('ZEUS_NOMINA') on conflict (nombre) do nothing;
insert into sistema (nombre) values ('NOMINA_WEB') on conflict (nombre) do nothing;

insert into sucursal (codigo, nombre) values ('SUC01','Sucursal Norte') on conflict (codigo) do nothing;
insert into sucursal (codigo, nombre) values ('SUC02','Sucursal Sur') on conflict (codigo) do nothing;