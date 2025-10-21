# Nomina Local Dev (PostgreSQL + MinIO + .NET 8 + React)

## Requisitos
- Docker
- .NET 8 SDK
- Node 18+

## 1) Infra local
```
docker compose up -d
```
MinIO: http://localhost:9001 (user/pass: minioadmin/minioadmin)

## 2) Base de datos
```
docker exec -i nomina_pg psql -U nomina -d nominaapp < sql/ddl.sql
```

## 3) Backend
```
cd backend
dotnet restore
dotnet run --urls http://localhost:5088
```
Swagger (auto): **agrega** Swashbuckle si deseas, o usa las rutas directamente.

## 4) Frontend
```
cd frontend
cp .env.example .env
npm i
npm run dev
```
Abrir http://localhost:5173

## Esquemas (mapeo)
Crea un esquema con `POST /esquemas` pasando un JSON como:
```json
{
  "sistemaId": "GUID-DEL-SISTEMA",
  "tipoDocumentoId": "GUID-DEL-TIPO",
  "version": "local-1",
  "definicion": {
    "destino": {
      "hoja": "Datos",
      "columnas": [
        {"dest":"Sucursal"},
        {"dest":"IdEmpleado"},
        {"dest":"Concepto"},
        {"dest":"Fecha"},
        {"dest":"Valor"}
      ]
    },
    "mapeosOrigen": [
      {"columnas": {
        "Sucursal":"SucursalNombre",
        "IdEmpleado":"EmpleadoId",
        "Concepto":"CodConcepto",
        "Fecha":"FechaStr",
        "Valor":"Importe"
      }}
    ]
  }
}
```

Luego crea un lote (`POST /lotes`) con los `archivoIds` confirmados y ejecuta `/lotes/{id}/run` para generar un Excel en MinIO (`outputs/`).

> Este es un esqueleto para desarrollo local. En AWS intercambia MinIO por S3, añade Cognito/Auth y Step Functions.