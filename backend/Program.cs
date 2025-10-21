using Amazon.S3;
using Amazon.S3.Model;
using Amazon;
using ClosedXML.Excel;
using Npgsql;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentVariables();
var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { ok = true }));

string pgConn = builder.Configuration.GetConnectionString("Postgres") 
    ?? "Host=localhost;Port=5432;Database=nominaapp;Username=nomina;Password=nomina123";
string s3Url = builder.Configuration["S3:ServiceUrl"] ?? "http://localhost:9000";
string s3Access = builder.Configuration["S3:AccessKey"] ?? "minioadmin";
string s3Secret = builder.Configuration["S3:SecretKey"] ?? "minioadmin";
string s3Bucket = builder.Configuration["S3_BUCKET"] ?? "app-nomina";

IAmazonS3 s3 = new AmazonS3Client(s3Access, s3Secret, new AmazonS3Config {
    ServiceURL = s3Url,
    ForcePathStyle = true,
    AuthenticationRegion = "us-east-1"
});

app.MapPost("/uploads/presign", (UploadPresign req) => {
    var key = $"inputs/{req.Sistema}/{req.Tipo}/{req.Sucursal}/{DateTime.UtcNow:yyyy/MM}/{Guid.NewGuid()}.xlsx";
    var pre = new GetPreSignedUrlRequest {
        BucketName = s3Bucket,
        Key = key,
        Verb = HttpVerb.PUT,
        Expires = DateTime.UtcNow.AddMinutes(10),
        ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
    };
    var url = s3.GetPreSignedURL(pre);
    return Results.Ok(new { url, key, bucket = s3Bucket });
});

app.MapPost("/uploads/confirm", async (ConfirmUpload req) => {
    using var conn = new NpgsqlConnection(pgConn);
    await conn.OpenAsync();
    using var cmd = new NpgsqlCommand(@"
        insert into archivo (sucursal_id, sistema_id, tipo_documento_id, nombre_original, s3_key, tamano_bytes)
        values (@suc, @sis, @td, @nom, @key, @size) returning id;", conn);
    cmd.Parameters.AddWithValue("@suc", (object?)req.SucursalId ?? DBNull.Value);
    cmd.Parameters.AddWithValue("@sis", (object?)req.SistemaId ?? DBNull.Value);
    cmd.Parameters.AddWithValue("@td", (object?)req.TipoDocumentoId ?? DBNull.Value);
    cmd.Parameters.AddWithValue("@nom", req.NombreOriginal);
    cmd.Parameters.AddWithValue("@key", req.S3Key);
    cmd.Parameters.AddWithValue("@size", (object?)req.TamanoBytes ?? DBNull.Value);
    var id = (Guid) (await cmd.ExecuteScalarAsync())!;
    return Results.Ok(new { archivoId = id });
});

app.MapGet("/uploads", async () => {
    using var conn = new NpgsqlConnection(pgConn);
    await conn.OpenAsync();
    using var cmd = new NpgsqlCommand(@"select id, nombre_original, s3_key, fecha_subida from archivo order by fecha_subida desc limit 200;", conn);
    using var reader = await cmd.ExecuteReaderAsync();
    var list = new List<object>();
    while (await reader.ReadAsync())
    {
        list.Add(new {
            id = reader.GetGuid(0),
            nombre_original = reader.GetString(1),
            s3_key = reader.GetString(2),
            fecha_subida = reader.GetDateTime(3)
        });
    }
    return Results.Ok(list);
});

app.MapPost("/lotes", async (CreateLote req) => {
    using var conn = new NpgsqlConnection(pgConn);
    await conn.OpenAsync();
    using var tx = await conn.BeginTransactionAsync();
    Guid loteId;
    using (var cmd = new NpgsqlCommand(@"insert into lote_unificacion (sistema_id, tipo_documento_id, esquema_id) values (@s, @t, @e) returning id;", conn, tx))
    {
        cmd.Parameters.AddWithValue("@s", (object?)req.SistemaId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@t", (object?)req.TipoDocumentoId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@e", req.EsquemaId);
        loteId = (Guid)(await cmd.ExecuteScalarAsync())!;
    }
    foreach (var a in req.ArchivoIds.Distinct())
    {
        using var cmd2 = new NpgsqlCommand(@"insert into lote_archivo (lote_id, archivo_id) values (@l, @a);", conn, tx);
        cmd2.Parameters.AddWithValue("@l", loteId);
        cmd2.Parameters.AddWithValue("@a", a);
        await cmd2.ExecuteNonQueryAsync();
    }
    await tx.CommitAsync();
    return Results.Ok(new { loteId });
});

// Procesa el lote de forma síncrona (demo local)
app.MapPost("/lotes/{loteId:guid}/run", async (Guid loteId) => {
    using var conn = new NpgsqlConnection(pgConn);
    await conn.OpenAsync();

    // Traer esquema JSON
    string esquemaJson;
    using (var c = new NpgsqlCommand(@"select e.json_def
        from lote_unificacion l join esquema e on e.id = l.esquema_id where l.id = @id;", conn))
    {
        c.Parameters.AddWithValue("@id", loteId);
        var obj = await c.ExecuteScalarAsync();
        if (obj == null) return Results.BadRequest("Esquema no encontrado para el lote.");
        esquemaJson = (string)obj;
    }
    var esquema = JsonSerializer.Deserialize<EsquemaDef>(esquemaJson, new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;

    // Traer archivos del lote
    var archivos = new List<(Guid id, string key)>();
    using (var c = new NpgsqlCommand(@"select a.id, a.s3_key
        from lote_archivo la join archivo a on a.id = la.archivo_id
        where la.lote_id = @id;", conn))
    {
        c.Parameters.AddWithValue("@id", loteId);
        using var r = await c.ExecuteReaderAsync();
        while (await r.ReadAsync())
            archivos.Add((r.GetGuid(0), r.GetString(1)));
    }

    // Leer todos y consolidar (simplificado: toma mapping del primer origen)
    var headers = esquema.destino.columnas.Select(c => c.dest).ToList();
    var rows = new List<Dictionary<string,string>>();

    foreach (var (_, key) in archivos)
    {
        using var obj = await s3.GetObjectAsync(s3Bucket, key);
        using var ms = new MemoryStream();
        await obj.ResponseStream.CopyToAsync(ms);
        ms.Position = 0;

        using var wb = new XLWorkbook(ms);
        var ws = wb.Worksheet(1);
        var headerRow = ws.Row(1);
        var srcCols = new List<string>();
        for (int c = 1; c <= ws.Row(1).LastCellUsed().Address.ColumnNumber; c++)
            srcCols.Add(headerRow.Cell(c).GetString());

        for (int r = 2; r <= ws.LastRowUsed().RowNumber(); r++)
        {
            var src = new Dictionary<string,string>();
            for (int c = 0; c < srcCols.Count; c++)
                src[srcCols[c]] = ws.Row(r).Cell(c+1).GetString();

            // Mapear
            var dest = new Dictionary<string,string>();
            foreach (var dcol in headers)
            {
                // usar el primer mapeo de origen
                var map = esquema.mapeosOrigen.FirstOrDefault();
                if (map != null && map.columnas.TryGetValue(dcol, out var srcKey) && src.TryGetValue(srcKey, out var val))
                    dest[dcol] = val;
                else
                    dest[dcol] = "";
            }
            rows.Add(dest);
        }
    }

    // Generar Excel final
    var outKey = $"outputs/{Guid.NewGuid()}.xlsx";
    using (var outMs = new MemoryStream())
    {
        using var outWb = new XLWorkbook();
        var outWs = outWb.AddWorksheet(esquema.destino.hoja ?? "Datos");
        for (int i = 0; i < headers.Count; i++)
            outWs.Cell(1, i+1).Value = headers[i];
        int rr = 2;
        foreach (var row in rows)
        {
            for (int i = 0; i < headers.Count; i++)
                outWs.Cell(rr, i+1).Value = row.GetValueOrDefault(headers[i], "");
            rr++;
        }
        outWs.Columns().AdjustToContents();
        outWb.SaveAs(outMs);
        outMs.Position = 0;
        await s3.PutObjectAsync(new PutObjectRequest {
            BucketName = s3Bucket,
            Key = outKey,
            InputStream = outMs,
            ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
        });
    }

    // Registrar salida
    Guid salidaId;
    using (var c = new NpgsqlCommand(@"insert into salida (lote_id, s3_key) values (@l, @k) returning id;", conn))
    {
        c.Parameters.AddWithValue("@l", loteId);
        c.Parameters.AddWithValue("@k", outKey);
        salidaId = (Guid)(await c.ExecuteScalarAsync())!;
    }

    return Results.Ok(new { salidaId, s3Key = outKey });
});

// Esquemas: crear y listar
app.MapPost("/esquemas", async (EsquemaDefWrap req) => {
    using var conn = new NpgsqlConnection(pgConn);
    await conn.OpenAsync();
    using var c = new NpgsqlCommand(@"insert into esquema (sistema_id, tipo_documento_id, version, json_def)
        values (@s,@t,@v,@j) returning id;", conn);
    c.Parameters.AddWithValue("@s", req.SistemaId);
    c.Parameters.AddWithValue("@t", req.TipoDocumentoId);
    c.Parameters.AddWithValue("@v", req.Version ?? "local");
    c.Parameters.AddWithValue("@j", JsonSerializer.Serialize(req.Definicion));
    var id = (Guid)(await c.ExecuteScalarAsync())!;
    return Results.Ok(new { esquemaId = id });
});

app.MapGet("/esquemas", async () => {
    using var conn = new NpgsqlConnection(pgConn);
    await conn.OpenAsync();
    using var c = new NpgsqlCommand(@"select id, version from esquema order by version desc;", conn);
    using var r = await c.ExecuteReaderAsync();
    var list = new List<object>();
    while (await r.ReadAsync())
        list.Add(new { id = r.GetGuid(0), version = r.GetString(1) });
    return Results.Ok(list);
});

app.Run();

// --- DTOs/classes ---
public record UploadPresign(string Sistema, string Tipo, string Sucursal);
public record ConfirmUpload(Guid? SucursalId, Guid? SistemaId, Guid? TipoDocumentoId, string NombreOriginal, string S3Key, long? TamanoBytes);
public record CreateLote(Guid? SistemaId, Guid? TipoDocumentoId, Guid EsquemaId, List<Guid> ArchivoIds);
public record EsquemaDefWrap(Guid SistemaId, Guid TipoDocumentoId, string? Version, EsquemaDef Definicion);

public class EsquemaDef {
    public Destino destino { get; set; } = new Destino();
    public List<MapOrigen> mapeosOrigen { get; set; } = new List<MapOrigen>();
}
public class Destino {
    public string? hoja { get; set; } = "Datos";
    public List<ColumnaDef> columnas { get; set; } = new List<ColumnaDef>();
}
public class ColumnaDef {
    public string dest { get; set; } = "";
}
public class MapOrigen {
    public Dictionary<string,string> columnas { get; set; } = new Dictionary<string,string>();
}