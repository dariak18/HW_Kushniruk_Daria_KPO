using VyshMarket.Common;
using VyshMarket.Orders;

var builder = WebApplication.CreateBuilder(args);
var db = new Database(builder.Configuration["DB_PATH"] ?? "orders.db");
var orders = new OrderStore(db);
orders.Initialize();
builder.RegisterWorker<PaymentResult>(db, Streams.Requests, Streams.Results, "orders", orders.Apply);

var app = builder.Build();
app.UseMarketApi(db);
app.MapPost("/orders", (HttpContext context, CreateOrder input) =>
{
    var order = orders.Create(context.UserId(), input);
    return Results.Created($"/orders/{order.Id}", order);
});
app.MapGet("/orders", (HttpContext context) => orders.List(context.UserId()));
app.MapGet("/orders/{id:guid}", (HttpContext context, Guid id) => orders.Get(context.UserId(), id));
app.Run();
