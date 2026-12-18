using VyshMarket.Common;
using VyshMarket.Payments;

var builder = WebApplication.CreateBuilder(args);
var db = new Database(builder.Configuration["DB_PATH"] ?? "payments.db");
var wallets = new Wallets(db);
wallets.Initialize();
builder.RegisterWorker<PaymentRequested>(db, Streams.Results, Streams.Requests, "payments", wallets.Charge);

var app = builder.Build();
app.UseMarketApi(db);
app.MapPost("/accounts", (HttpContext c) => Results.Created("/accounts/balance", wallets.Create(c.UserId())));
app.MapPost("/accounts/top-ups", (HttpContext c, TopUp input) => wallets.Deposit(c.UserId(), input.Amount));
app.MapGet("/accounts/balance", (HttpContext c) => wallets.Balance(c.UserId()));
app.Run();
