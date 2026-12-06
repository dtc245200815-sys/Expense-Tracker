using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

var builder=Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<AssignmentWorker>();
await builder.Build().RunAsync();

class AssignmentWorker(IConfiguration config,ILogger<AssignmentWorker> log) : BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken token) {
        while(!token.IsCancellationRequested) {
            try {
                var factory=new ConnectionFactory { HostName=config["RabbitMq:Host"]??"localhost",UserName=config["RabbitMq:User"]??"supportmq",Password=config["RabbitMq:Password"]??"supportmq123",DispatchConsumersAsync=true };
                using var conn=factory.CreateConnection(); using var ch=conn.CreateModel();
                ch.ExchangeDeclare("support.events","topic",durable:true);
                ch.QueueDeclare("ticket.assignment",durable:true,exclusive:false,autoDelete:false);
                ch.QueueBind("ticket.assignment","support.events","ticket.created");
                var consumer=new AsyncEventingBasicConsumer(ch);
                consumer.Received += async (_,e) => {
                    try {
                        using var doc=JsonDocument.Parse(Encoding.UTF8.GetString(e.Body.ToArray())); var root=doc.RootElement;
                        var id=root.GetProperty("ticketId").GetGuid(); var requester=root.GetProperty("requesterId").GetString()!;
                        var priority=root.GetProperty("priority").GetString()??"Normal";
                        var group=priority is "Urgent" or "High" ? "Priority Support" : "General Support";
                        var agent=priority=="Urgent"?"Agent 01":priority=="High"?"Agent 02":"Agent 03";
                        await using var db=new NpgsqlConnection(config.GetConnectionString("Postgres")); await db.OpenAsync(token);
                        await using var tx=await db.BeginTransactionAsync(token);
                        await using(var cmd=new NpgsqlCommand("UPDATE tickets SET assigned_group=@g,assigned_agent=@a,status='Assigned',updated_at=NOW() WHERE id=@id AND status='New'",db,tx)) {
                            cmd.Parameters.AddWithValue("g",group); cmd.Parameters.AddWithValue("a",agent); cmd.Parameters.AddWithValue("id",id);
                            if(await cmd.ExecuteNonQueryAsync(token)>0) {
                                await using var hist=new NpgsqlCommand("INSERT INTO ticket_history(ticket_id,event_type,detail,changed_by) VALUES(@id,'Assigned',@detail,'assignment-worker')",db,tx);
                                hist.Parameters.AddWithValue("id",id); hist.Parameters.AddWithValue("detail",$"Assigned to {group} / {agent}"); await hist.ExecuteNonQueryAsync(token);
                            }
                        }
                        await tx.CommitAsync(token);
                        var update=new { ticketId=id,requesterId=requester,changeType="Assigned",value=$"{group} / {agent}" };
                        ch.BasicPublish("support.events","ticket.updated",null,Encoding.UTF8.GetBytes(JsonSerializer.Serialize(update)));
                        ch.BasicAck(e.DeliveryTag,false);
                        log.LogInformation("Ticket {Id} assigned to {Group} / {Agent}",id,group,agent);
                    } catch(Exception ex) { log.LogError(ex,"Assignment failed"); ch.BasicNack(e.DeliveryTag,false,true); }
                };
                ch.BasicConsume("ticket.assignment",false,consumer);
                while(conn.IsOpen&&!token.IsCancellationRequested) await Task.Delay(1000,token);
            } catch(OperationCanceledException) { break; }
              catch(Exception ex) { log.LogWarning(ex,"Worker reconnecting"); await Task.Delay(3000,token); }
        }
    }
}
