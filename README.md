# Mandrill.net

Simple, cross-platform Mandrill api wrapper for .NET Core

[![Coverage Status](https://coveralls.io/repos/github/feinoujc/Mandrill.net/badge.svg?branch=main)](https://coveralls.io/github/feinoujc/Mandrill.net?branch=main)
<a href="http://www.nuget.org/packages/Mandrill.net/"><img src="https://img.shields.io/nuget/v/Mandrill.net.svg" title="NuGet Status"></a>

## API Docs

https://mandrillapp.com/api/docs/

## Getting Started

```ps
dotnet add package Mandrill.net

# use Mandrill with HttpClientFactory
dotnet add package Mandrill.net.Extensions.DependencyInjection
```


### Send a new transactional message through Mandrill

```cs
var api = new MandrillApi("YOUR_API_KEY_GOES_HERE");
var message = new MandrillMessage("from@example.com", "to@example.com",
                "hello mandrill!", "...how are you?");
var result = await api.Messages.SendAsync(message);
```

### Send a new transactional message through Mandrill using a template

```cs
var api = new MandrillApi("YOUR_API_KEY_GOES_HERE");
var message = new MandrillMessage();
message.FromEmail = "no-reply@acme.com";
message.AddTo("recipient@example.com");
message.ReplyTo = "customerservice@acme.com";
//supports merge var content as string
message.AddGlobalMergeVars("invoice_date", DateTime.Now.ToShortDateString());
//or as objects (handlebar templates only)
message.AddRcptMergeVars("recipient@example.com", "invoice_details", new[]
{
    new Dictionary<string, object>
    {
        {"sku", "apples"},
        {"qty", 4},
        {"price", "0.40"}
    },
    new Dictionary<string, object>
    {
        {"sku", "oranges"},
        {"qty", 6},
        {"price", "0.30"}

    }
});

var result = await api.Messages.SendTemplateAsync(message, "customer-invoice");

```


### Service Registration

It is recommended that you do not create an instance of the `MandrillApi` for every request, to effectively pool connections to mandrill, and prevent socket exhaustion in your app. If you are using .net dependency injection, you can use the `Mandrill.net.Extensions.DependencyInjection` package which includes a `IServiceCollection.AddMandrill()` extension method, allowing you to register all the needed interfaces and also customize the [HttpClientFactory](https://docs.microsoft.com/en-us/dotnet/architecture/microservices/implement-resilient-applications/use-httpclientfactory-to-implement-resilient-http-requests) to efficiently manage the HttpClient connections.

```cs
using Microsoft.Extensions.DependencyInjection;
using Mandrill;
using Mandrill.Model;
using Mandrill.Extensions.DependencyInjection;

var services = ConfigureServices(new ServiceCollection()).BuildServiceProvider();
var api = services.GetRequiredService<IMandrillApi>();
// we can also target specific mandrill api endpoint interfaces...
//var messagesApi = services.GetRequiredService<IMandrillMessagesApi>();
var message = new MandrillMessage("from@example.com", "to@example.com",
        "hello mandrill!", "...how are you?");
var result = await api.Messages.SendAsync(message);

static IServiceCollection ConfigureServices(IServiceCollection services)
{
    services.AddMandrill(options =>
    {
        options.ApiKey = "YOUR_API_KEY_GOES_HERE"; // Load the api key from configuration
    });

    return services;
}
```


### Processing a web hook batch

Mandrill sends a HEAD request to verify the endpoint before activating it, and then POSTs batches of up to 1,000 events as `application/x-www-form-urlencoded` with a `mandrill_events` field. Use minimal APIs to handle both:

```cs
// HEAD request: Mandrill sends this to verify the endpoint is reachable
app.MapMethods("/api/webhooks/mandrill", ["HEAD"], () => Results.Ok());

// POST request: Mandrill sends batches of events
app.MapPost("/api/webhooks/mandrill", async (HttpRequest request) =>
{
    if (!request.Headers.TryGetValue("X-Mandrill-Signature", out var signature))
    {
        return Results.Unauthorized();
    }

    var form = await request.ReadFormAsync();
    var body = form["mandrill_events"].ToString();

    var events = MandrillMessageEvent.ParseMandrillEvents(body);

    // accept an empty test request (Mandrill sends one when the HEAD request fails)
    if (events.Count == 0)
    {
        return Results.Accepted();
    }

    // If your app runs behind a reverse proxy (e.g. nginx, a cloud load balancer), request.Scheme
    // and request.Host must reflect the original public URL — not the proxy's internal address —
    // otherwise signature verification will fail. Configure forwarded headers middleware:
    // https://learn.microsoft.com/aspnet/core/host-and-deploy/proxy-load-balancer
    var url = new Uri($"{request.Scheme}://{request.Host}{request.Path}");
    if (!WebHookSignatureHelper.VerifyWebHookSignature(signature, "WEBHOOK_SECRET_KEY_HERE", url,
        form.ToDictionary(x => x.Key, x => x.Value.ToString())))
    {
        return Results.Forbid();
    }

    foreach (var messageEvent in events)
    {
        // do something with the event
    }

    return Results.Ok();
});
```

### Handling large inbound webhooks

Inbound events carry the raw MIME message, attachments and inline images, so one email can use a lot of memory. If you don't need those parts, leave them out while parsing. Verify the signature first, so that unsigned requests are never parsed:

```cs
var body = form["mandrill_events"].ToString();

// the test request has no events and is not signed with your webhook key
if (body == "[]")
{
    return Results.Accepted();
}

if (!WebHookSignatureHelper.VerifyWebHookSignature(signature, "WEBHOOK_SECRET_KEY_HERE", url,
    form.ToDictionary(x => x.Key, x => x.Value.ToString())))
{
    return Results.Forbid();
}

var events = MandrillInboundEvent.ParseMandrillEvents(body,
    MandrillInboundParseOptions.Lightweight with { MaxBodyChars = 100_000 });
```

`Lightweight` leaves `RawMsg` null and `Attachments` and `Images` empty. `MaxBodyChars` truncates `Html` and `Text`. You can also turn each part on or off with `IncludeRawMsg`, `IncludeAttachments` and `IncludeImages`.

## Building

```sh
dotnet build
```

## Testing

**You must set the user environment variable MANDRILL_API_KEY in order to run these tests. Go to https://mandrillapp.com/ to obtain an api key.**

**In order for the email from address to match your allowed sending domains, you can set MANDRILL_SENDING_DOMAIN to match your account.**

Settings are read from [user secrets](https://learn.microsoft.com/aspnet/core/security/app-secrets) first, then environment variables (see `tests/TestConfig.cs`):

```sh
dotnet user-secrets set Mandrill:ApiKey xxxxxxxxx --project tests
dotnet user-secrets set Mandrill:SendingDomain acme.com --project tests
```

```sh
# or include MANDRILL_API_KEY and MANDRILL_SENDING_DOMAIN in your env. For example:
# MANDRILL_API_KEY=xxxxxxxxx MANDRILL_SENDING_DOMAIN=acme.com dotnet test --project tests
dotnet test --project tests
```

Tests use [xUnit v3](https://xunit.net/) on [Microsoft.Testing.Platform](https://learn.microsoft.com/dotnet/core/testing/microsoft-testing-platform-intro) (enabled for `dotnet test` via `global.json`, requires the .NET 10 SDK). Platform options are passed directly to `dotnet test`, for example:

```sh
# filter to a category, write a TRX report and lcov coverage to ./TestResults
dotnet test --project tests --filter-trait "Category=messages"   --results-directory TestResults --report-trx   --coverlet --coverlet-output-format lcov
```

The test project is also a standalone executable, so `dotnet run --project tests` (or running `tests/bin/<Configuration>/net10.0/Tests`) works too.

## API coverage

See [this issue](https://github.com/feinoujc/Mandrill.net/issues/1) to track progress of api implementation
