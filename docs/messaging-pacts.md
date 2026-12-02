Messaging Pacts
===============

Messaging pacts work similarly to synchronous request/response pacts in that there is still a consumer
and a producer. The consumer defines the messages it expects to receive (including metadata and the
message contents) and the producer is verified to ensure that the messages it produces meet those
expectations.

It's important to ensure that any given consumer or provider name doesn't have both request/response and
messaging pacts. If you have a HTTP API which also sends and/or receives messages, make sure the two different
types use two different names, for example "Stock Broker API" and "Stock Broker Messaging".

Sample
------

See the [sample](../samples/OrdersApi/) for additional detail.

Consumer Tests
--------------

Consumer tests are very similar to request/response pacts. Your consumer specifies which messages it wishes
to receive and PactNet generates a pact file which contains all of the specified interactions.

In code, this is:

```csharp
public class StockEventProcessorTests
{
    private readonly IMessagePactBuilderV4 messagePact;

    public StockEventProcessorTests(ITestOutputHelper output)
    {
        IPactV4 v4 = Pact.V4("Stock Event Consumer", "Stock Event Producer", new PactConfig
        {
            PactDir = "../../../pacts/",
            DefaultJsonSettings = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            },
            Outputters = new[]
            {
                new XUnitOutput(output)
            }
        });

        this.messagePact = v4.WithMessageInteractions();
    }

    [Fact]
    public void ReceiveSomeStockEvents()
    {
        this.messagePact
            .ExpectsToReceive("some stock ticker events")
            .Given("A list of events is pushed to the queue")
            .WithMetadata("key", "valueKey")
            .WithReference("AsyncAPI", "operationId", "receiveStockTickerEvents")  // links to AsyncAPI spec
            .WithJsonContent(Match.MinType(new
            {
                Name = Match.Type("AAPL"),
                Price = Match.Decimal(1.23m),
                Timestamp = Match.Type(14.February(2022).At(13, 14, 15, 678))
            }, 1))
            .Verify<ICollection<StockEvent>>(events =>
            {
                events.Should().BeEquivalentTo(new[]
                {
                    new StockEvent
                    {
                        Name = "AAPL",
                        Price = 1.23m,
                        Timestamp = 14.February(2022).At(13, 14, 15, 678)
                    }
                });
            });
    }
}
```

After all of your consumer tests have passed a message pact file is written to disk. This file will be used
during the provider verification tests.

Provider Tests
--------------

Provider tests look very similar to request/response pacts, but with one big difference; you must register a
handler for each interaction which generates a sample message.

The key difference for mesaging pacts is that the transport used is not via HTTP. It would be unreasonable
for PactNet to attempt to implement all the different transports that these messages could use - such as
Kafka, RabbitMQ, ZeroMQ, etc - and so internally the messages are simulated during the provider verification
stage. This is done transparently and so you don't need to worry about how this is achieved.

In code, this is:

```csharp
public class StockEventGeneratorTests : IDisposable
{
    private readonly PactVerifier verifier;

    public StockEventGeneratorTests()
    {
        this.verifier = new PactVerifier("Stock Event Producer");
    }

    public void Dispose()
    {
        // make sure you dispose the verifier to stop the internal messaging server
        GC.SuppressFinalize(this);
        this.verifier.Dispose();
    }

    [Fact]
    public void EnsureEventApiHonoursPactWithConsumer()
    {
        string pactPath = Path.Combine("..",
                                       "..",
                                       "..",
                                       "..",
                                       "Consumer.Tests",
                                       "pacts",
                                       "Stock Event Consumer-Stock Event Producer.json");

        var defaultSettings = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        this.verifier
            .WithMessages(scenarios =>
            {
                // register the responses to each interaction
                // the descriptions must match those in the pact file(s)
                scenarios.Add("a single event", () => new StockEvent
                         {
                             Name = "AAPL",
                             Price = 1.23m
                         })
                         .Add("some stock ticker events", builder =>
                         {
                             builder.WithMetadata(new
                                    {
                                        ContentType = "application/json",
                                        Key = "value"
                                    })
                                    .WithContent(()=>new[]
                                    {
                                        new StockEvent { Name = "AAPL", Price = 1.23m },
                                        new StockEvent { Name = "TSLA", Price = 4.56m }
                                    });
                         });
            }, defaultSettings)
            .WithFileSource(new FileInfo(pactPath))
            .Verify();
    }
}
```

Synchronous (Request/Response) Messages
----------------------------------------

> This is a V4-only pact feature (`Pact.V4(...)`). It's used for message flows that expect a reply
> to each request - for example an AsyncAPI operation with a `reply` block.

Unlike the fire-and-forget messages above, a synchronous message interaction has both a request and a
response. The consumer specifies the expected request and response content, PactNet feeds the
generated request (matchers stripped, generators applied) to your handler under test, and checks the
value your handler returns against the response's matchers before writing the pact file. For example
`Match.Type("shipped")` accepts any string, `Match.Integer(12)` any integer, `Match.Decimal(12.5)` any
decimal, and `Match.Regex(...)` any value in the given format, such as a datetime. Values without a
matcher must be equal, and extra properties in the response are allowed.

In code, this is:

```csharp
public class OrderLookupConsumerTests
{
    private readonly ISyncMessagePactBuilderV4 messagePact;

    public OrderLookupConsumerTests(ITestOutputHelper output)
    {
        IPactV4 v4 = Pact.V4("Order Lookup Consumer", "Order Lookup Producer", new PactConfig
        {
            PactDir = "../../../pacts/",
            Outputters = new[]
            {
                new XUnitOutput(output)
            }
        });

        this.messagePact = v4.WithSynchronousMessageInteractions();
    }

    [Fact]
    public void LooksUpAnOrder()
    {
        this.messagePact
            .ExpectsToReceive("a request for an order")
            .Given("order 1234 exists")
            .WithReference("AsyncAPI", "operationId", "getOrder")
            .WithRequestMetadata("priority", 1)
            .WithRequestJsonContent(new { OrderId = Match.Type("1234") })
            .WithResponseMetadata("replyTo", Match.Regex("orders-reply", "^orders-"))
            .WithResponseJsonContent(new { Status = Match.Type("shipped") })
            .Verify<OrderRequest, OrderStatus>(request =>
            {
                OrderStatus response = this.orderLookupClient.Lookup(request);
                return response;
            });
    }
}
```

Metadata values are serialised as JSON, so they keep their type (`1` is a number, `"1"` is a string) and can be
matchers. `WithReference` links the interaction to an external resource such as an AsyncAPI operation; it's
written to the pact under `comments.references.{group}.{name}`.

As with fire-and-forget messages, a pact file is written to disk once all consumer tests have passed

Troubleshooting
--------------

The internal messaging provider uses IPv4 loopback (`127.0.0.1`) by default.
In an IPv6-only environment where `localhost` resolves to IPv6 loopback,
configure it when creating the verifier:

```csharp
var verifier = new PactVerifier("Stock Event Producer", new PactVerifierConfig
{
    MessageProviderHost = "localhost"
});
```

Only `127.0.0.1` and `localhost` are supported. IPv6 literals are not supported
by `HttpListener` on Unix. When verifying HTTP and messages together, the native
verifier uses the HTTP endpoint's host for message requests as well. Use
`localhost` or the configured loopback address for the HTTP endpoint; with
`MessageProviderHost = "localhost"`, use `localhost` for the HTTP endpoint too.
If a v4 pact contains both message & HTTP interactions, configure `WithHttpEndpoint`. The `/pact-messages/` path is reserved for the message
proxy; an HTTP interaction targeting that path can be routed to the message
handler when no HTTP endpoint is configured.
