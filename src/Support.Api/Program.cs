using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Npgsql;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSignalR();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyHeader().AllowAnyMethod().SetIsOriginAllowed(_ => true).AllowCredentials()));
builder.Services.AddSingleton<Database>();
builder.Services.AddSingleton<RabbitPublisher>();
builder.Services.AddHostedService<UpdatedEventConsumer>();
var app = builder.Build();
app.UseCors();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseSwagger();
app.UseSwaggerUI();
app.MapHub<NotificationHub>("/hubs/notifications");
await app.Services.GetRequiredService<Database>().InitializeAsync();

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));

app.MapPost("/tickets", async (CreateTicket req, Database db, RabbitPublisher mq) =>
{
    if (string.IsNullOrWhiteSpace(req.RequesterName) || string.IsNullOrWhiteSpace(req.RequesterEmail) ||
        string.IsNullOrWhiteSpace(req.Subject) || string.IsNullOrWhiteSpace(req.Description))
        return Results.BadRequest(new { message = "Vui lòng nhập đầy đủ thông tin." });

    var priorities = new[] { "Low", "Normal", "High", "Urgent" };
    var priority = priorities.FirstOrDefault(x => x.Equals(req.Priority, StringComparison.OrdinalIgnoreCase)) ?? "Normal";
    var id = Guid.NewGuid();
    var requesterId = string.IsNullOrWhiteSpace(req.RequesterId) ? req.RequesterEmail.Trim().ToLowerInvariant() : req.RequesterId.Trim();

    await db.ExecuteAsync("""
      INSERT INTO tickets(id,requester_id,requester_name,requester_email,subject,description,priority,status)
      VALUES(@id,@rid,@name,@email,@subject,@description,@priority,'New')
      """, c => {
        c.Parameters.AddWithValue("id", id); c.Parameters.AddWithValue("rid", requesterId);
        c.Parameters.AddWithValue("name", req.RequesterName.Trim()); c.Parameters.AddWithValue("email", req.RequesterEmail.Trim());
        c.Parameters.AddWithValue("subject", req.Subject.Trim()); c.Parameters.AddWithValue("description", req.Description.Trim());
        c.Parameters.AddWithValue("priority", priority);
      });
    await db.HistoryAsync(id, "Created", "Ticket created by requester", requesterId);
    await mq.PublishAsync("ticket.created", new { ticketId = id, requesterId, priority, subject = req.Subject });
    return Results.Created($"/tickets/{id}", new { id, requesterId, status = "New", message = "Đã tiếp nhận yêu cầu." });
});

app.MapGet("/tickets", async (Database db, string? status, string? priority) =>
    Results.Ok(await db.ListTicketsAsync(status, priority)));

app.MapGet("/tickets/{id:guid}", async (Guid id, Database db) => {
    var ticket = await db.GetTicketAsync(id);
    return ticket is null ? Results.NotFound() : Results.Ok(new { ticket, history = await db.GetHistoryAsync(id) });
});

app.MapGet("/users/{userId}/tickets", async (string userId, Database db) =>
    Results.Ok(await db.UserTicketsAsync(userId)));

app.MapPatch("/tickets/{id:guid}/status", async (Guid id, ChangeStatus req, Database db, RabbitPublisher mq) => {
    var valid = new[] { "New", "Assigned", "InProgress", "Resolved" };
    var status = valid.FirstOrDefault(x => x.Equals(req.Status, StringComparison.OrdinalIgnoreCase));
    if (status is null) return Results.BadRequest(new { message = "Trạng thái không hợp lệ." });
    var ticket = await db.GetTicketAsync(id);
    if (ticket is null) return Results.NotFound();
    await db.ExecuteAsync("UPDATE tickets SET status=@status,updated_at=NOW() WHERE id=@id", c => {
        c.Parameters.AddWithValue("status", status); c.Parameters.AddWithValue("id", id);
    });
    await db.HistoryAsync(id, "StatusChanged", $"{ticket.Status} -> {status}", req.ChangedBy ?? "system");
    await mq.PublishAsync("ticket.updated", new { ticketId = id, requesterId = ticket.RequesterId, changeType = "StatusChanged", value = status });
    return Results.Ok(new { id, status });
});
app.Run();

record CreateTicket(string RequesterName, string RequesterEmail, string Subject, string Description, string? Priority, string? RequesterId);
record ChangeStatus(string Status, string? ChangedBy);
record Ticket(Guid Id, string RequesterId, string RequesterName, string RequesterEmail, string Subject, string Description, string Priority, string Status, string? AssignedGroup, string? AssignedAgent, DateTime CreatedAt, DateTime UpdatedAt);

class NotificationHub : Hub {
    public override async Task OnConnectedAsync() {
        var userId = Context.GetHttpContext()?.Request.Query["userId"].ToString();
        if (!string.IsNullOrWhiteSpace(userId)) await Groups.AddToGroupAsync(Context.ConnectionId, "user:" + userId);
        await base.OnConnectedAsync();
    }
}

class Database(IConfiguration config) {
    readonly string cs = config.GetConnectionString("Postgres")!;
    NpgsqlConnection Conn() => new(cs);
    public async Task InitializeAsync() {
        await using var c = Conn(); await c.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
        CREATE TABLE IF NOT EXISTS tickets(
          id UUID PRIMARY KEY, requester_id TEXT NOT NULL, requester_name TEXT NOT NULL,
          requester_email TEXT NOT NULL, subject TEXT NOT NULL, description TEXT NOT NULL,
          priority TEXT NOT NULL DEFAULT 'Normal', status TEXT NOT NULL DEFAULT 'New',
          assigned_group TEXT, assigned_agent TEXT,
          created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(), updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW());
        CREATE TABLE IF NOT EXISTS ticket_history(
          id BIGSERIAL PRIMARY KEY, ticket_id UUID NOT NULL REFERENCES tickets(id) ON DELETE CASCADE,
          event_type TEXT NOT NULL, detail TEXT NOT NULL, changed_by TEXT NOT NULL,
          created_at TIMESTAMPTZ NOT NULL DEFAULT NOW());
        CREATE INDEX IF NOT EXISTS ix_ticket_requester ON tickets(requester_id);
        """, c);
        await cmd.ExecuteNonQueryAsync();
    }
    public async Task ExecuteAsync(string sql, Action<NpgsqlCommand> bind) {
        await using var c=Conn(); await c.OpenAsync(); await using var cmd=new NpgsqlCommand(sql,c); bind(cmd); await cmd.ExecuteNonQueryAsync();
    }
    public Task HistoryAsync(Guid id,string type,string detail,string by) => ExecuteAsync(
        "INSERT INTO ticket_history(ticket_id,event_type,detail,changed_by) VALUES(@id,@type,@detail,@by)", c => {
            c.Parameters.AddWithValue("id",id); c.Parameters.AddWithValue("type",type);
            c.Parameters.AddWithValue("detail",detail); c.Parameters.AddWithValue("by",by);
        });
    const string Select = "SELECT id,requester_id,requester_name,requester_email,subject,description,priority,status,assigned_group,assigned_agent,created_at,updated_at FROM tickets";
    async Task<List<Ticket>> ReadAsync(NpgsqlCommand cmd) {
        await using var r=await cmd.ExecuteReaderAsync(); var rows=new List<Ticket>();
        while(await r.ReadAsync()) rows.Add(new Ticket(r.GetGuid(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetString(6),r.GetString(7),r.IsDBNull(8)?null:r.GetString(8),r.IsDBNull(9)?null:r.GetString(9),r.GetDateTime(10),r.GetDateTime(11)));
        return rows;
    }
    public async Task<List<Ticket>> ListTicketsAsync(string? status,string? priority) {
        await using var c=Conn(); await c.OpenAsync();
        await using var cmd=new NpgsqlCommand(Select+" WHERE (@s IS NULL OR status=@s) AND (@p IS NULL OR priority=@p) ORDER BY created_at DESC LIMIT 200",c);
        cmd.Parameters.AddWithValue("s",(object?)status??DBNull.Value); cmd.Parameters.AddWithValue("p",(object?)priority??DBNull.Value);
        return await ReadAsync(cmd);
    }
    public async Task<List<Ticket>> UserTicketsAsync(string userId) {
        await using var c=Conn(); await c.OpenAsync(); await using var cmd=new NpgsqlCommand(Select+" WHERE requester_id=@id ORDER BY created_at DESC",c);
        cmd.Parameters.AddWithValue("id",userId); return await ReadAsync(cmd);
    }
    public async Task<Ticket?> GetTicketAsync(Guid id) {
        await using var c=Conn(); await c.OpenAsync(); await using var cmd=new NpgsqlCommand(Select+" WHERE id=@id",c);
        cmd.Parameters.AddWithValue("id",id); return (await ReadAsync(cmd)).FirstOrDefault();
    }
    public async Task<List<object>> GetHistoryAsync(Guid id) {
        await using var c=Conn(); await c.OpenAsync(); await using var cmd=new NpgsqlCommand("SELECT event_type,detail,changed_by,created_at FROM ticket_history WHERE ticket_id=@id ORDER BY created_at",c);
        cmd.Parameters.AddWithValue("id",id); await using var r=await cmd.ExecuteReaderAsync(); var rows=new List<object>();
        while(await r.ReadAsync()) rows.Add(new { eventType=r.GetString(0), detail=r.GetString(1), changedBy=r.GetString(2), createdAt=r.GetDateTime(3) });
        return rows;
    }
}
class RabbitPublisher(IConfiguration config) {
    public Task PublishAsync(string key, object value) {
        var f=new ConnectionFactory { HostName=config["RabbitMq:Host"]??"localhost", UserName=config["RabbitMq:User"]??"supportmq", Password=config["RabbitMq:Password"]??"supportmq123" };
        using var conn=f.CreateConnection(); using var ch=conn.CreateModel();
        ch.ExchangeDeclare("support.events","topic",durable:true);
        var body=Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value));
        var props=ch.CreateBasicProperties(); props.Persistent=true; ch.BasicPublish("support.events",key,props,body);
        return Task.CompletedTask;
    }
}
class UpdatedEventConsumer(IConfiguration config,IHubContext<NotificationHub> hub,ILogger<UpdatedEventConsumer> log) : BackgroundService {
    protected override Task ExecuteAsync(CancellationToken token) => Task.Run(async () => {
        while(!token.IsCancellationRequested) {
            try {
                var f=new ConnectionFactory { HostName=config["RabbitMq:Host"]??"localhost",UserName=config["RabbitMq:User"]??"supportmq",Password=config["RabbitMq:Password"]??"supportmq123",DispatchConsumersAsync=true };
                using var conn=f.CreateConnection(); using var ch=conn.CreateModel();
                ch.ExchangeDeclare("support.events","topic",durable:true); var q=ch.QueueDeclare().QueueName;
                ch.QueueBind(q,"support.events","ticket.updated");
                var consumer=new AsyncEventingBasicConsumer(ch);
                consumer.Received += async (_,e) => {
                    try { using var doc=JsonDocument.Parse(e.Body.ToArray()); var user=doc.RootElement.GetProperty("requesterId").GetString()!;
                        await hub.Clients.Group("user:"+user).SendAsync("TicketUpdated",Encoding.UTF8.GetString(e.Body.ToArray()),token);
                        ch.BasicAck(e.DeliveryTag,false);
                    } catch(Exception ex) { log.LogError(ex,"SignalR notification failed"); ch.BasicNack(e.DeliveryTag,false,true); }
                };
                ch.BasicConsume(q,false,consumer);
                while(conn.IsOpen&&!token.IsCancellationRequested) await Task.Delay(1000,token);
            } catch(OperationCanceledException) { break; }
              catch(Exception ex) { log.LogWarning(ex,"RabbitMQ reconnecting"); await Task.Delay(3000,token); }
        }
    },token);
}
