using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using PactNet.Exceptions;
using PactNet.Output.Xunit;
using PactNet.Verifier;
using PactNet.Verifier.Messaging;
using Xunit;
using Xunit.Abstractions;

namespace PactNet.Tests.Verifier.Messaging
{
    [Collection("Messaging verifier")]
    public class MessagingProviderTests : IDisposable
    {
        private static readonly JsonSerializerOptions Settings = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault
        };

        private readonly MessagingProvider provider;
        private readonly HttpClient client;

        private readonly Mock<IMessageScenarios> mockScenarios;

        public MessagingProviderTests(ITestOutputHelper output)
        {
            this.mockScenarios = new Mock<IMessageScenarios>();

            this.provider = new MessagingProvider(new PactVerifierConfig
            {
                Outputters = new[]
                {
                    new XunitOutput(output)
                },
                LogLevel = PactLogLevel.Debug
            }, this.mockScenarios.Object);

            Uri uri = this.provider.Start(Settings);
            this.client = new HttpClient { BaseAddress = uri };
        }

        public void Dispose()
        {
            this.provider.Dispose();
        }

        [Fact]
        public void Start_UsesIpv4LoopbackAddress()
        {
            this.client.BaseAddress.Host.Should().Be("127.0.0.1");
        }

        [Fact]
        public async Task HandleMessage_LocalhostHost_IsAccepted()
        {
            using var localhostClient = new HttpClient
            {
                BaseAddress = new UriBuilder(this.client.BaseAddress) { Host = "localhost" }.Uri
            };

            HttpResponseMessage response = await localhostClient.DeleteAsync(string.Empty);

            response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        }

        [Fact]
        public async Task Start_WithLocalhost_AcceptsRequests()
        {
            using var localhostProvider = new MessagingProvider(new PactVerifierConfig
            {
                MessageProviderHost = "localhost"
            }, this.mockScenarios.Object);
            Uri uri = localhostProvider.Start(Settings);
            using var handler = new HttpClientHandler { UseProxy = false };
            using var localhostClient = new HttpClient(handler) { BaseAddress = uri };

            HttpResponseMessage response = await localhostClient.DeleteAsync(string.Empty);

            uri.Host.Should().Be("localhost");
            response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        }

        [Theory]
        [InlineData("127.0.0.1")]
        [InlineData("localhost")]
        public async Task Start_WhenPrefixIsRegistered_RetriesAnotherPort(string occupiedHost)
        {
            using var freeSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            freeSocket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            int freePort = ((IPEndPoint)freeSocket.LocalEndPoint).Port;
            int occupiedPort = FindFreePort();
            using var occupiedListener = new HttpListener();
            occupiedListener.Prefixes.Add($"http://{occupiedHost}:{occupiedPort}/pact-messages/");
            occupiedListener.Start();

            freeSocket.Close();
            using var retryingProvider = new MessagingProvider(new PactVerifierConfig(), this.mockScenarios.Object);
            Uri uri = retryingProvider.Start(Settings, new[] { occupiedPort, freePort });

            uri.Port.Should().Be(freePort);
            if (occupiedHost == "localhost")
            {
                using var firstPrefix = new HttpListener();
                firstPrefix.Prefixes.Add($"http://127.0.0.1:{occupiedPort}/pact-messages/");
                firstPrefix.Start();
            }

            using var handler = new HttpClientHandler { UseProxy = false };
            using var retryClient = new HttpClient(handler) { BaseAddress = uri };
            HttpResponseMessage response = await retryClient.DeleteAsync(string.Empty);
            response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        }

        [Fact]
        public void Start_WhenCandidatePortsAreExhausted_Throws()
        {
            int occupiedPort = FindFreePort();
            using var occupiedListener = new HttpListener();
            occupiedListener.Prefixes.Add($"http://127.0.0.1:{occupiedPort}/pact-messages/");
            occupiedListener.Start();

            using var retryingProvider = new MessagingProvider(new PactVerifierConfig(), this.mockScenarios.Object);
            Action start = () => retryingProvider.Start(Settings, new[] { occupiedPort });

            start.Should().Throw<PactFailureException>()
                 .WithInnerException<InvalidOperationException>()
                 .WithMessage("There are no available local ports to start the messaging provider");
        }

        [Fact]
        public void Start_WhenPortIsInvalid_DoesNotRetry()
        {
            using var invalidProvider = new MessagingProvider(new PactVerifierConfig(), this.mockScenarios.Object);
            Action start = () => invalidProvider.Start(Settings, new[] { 65536, FindFreePort() });

            start.Should().Throw<PactFailureException>().WithInnerException<ArgumentOutOfRangeException>();
        }

        private static int FindFreePort()
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            return ((IPEndPoint)socket.LocalEndPoint).Port;
        }

        [Theory]
        [InlineData(null)]
        [InlineData("0.0.0.0")]
        [InlineData("192.0.2.1")]
        [InlineData("::1")]
        public void Start_WithInvalidHost_Throws(string address)
        {
            using var invalidProvider = new MessagingProvider(new PactVerifierConfig
            {
                MessageProviderHost = address
            }, this.mockScenarios.Object);

            Action start = () => invalidProvider.Start(Settings);

            start.Should().Throw<ArgumentException>();
        }

        [Fact]
        public async Task HandleMessage_InvalidHttpMethod_ReturnsMethodNotAllowed()
        {
            HttpResponseMessage response = await this.client.DeleteAsync(string.Empty);

            response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        }

        [Fact]
        public async Task HandleMessage_InvalidInteractionBody_ReturnsError()
        {
            StringContent content = new StringContent("foo");

            HttpResponseMessage response = await this.client.PostAsync(string.Empty, content);

            response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        }

        [Fact]
        public async Task HandleMessage_NoDescription_ReturnsBadRequest()
        {
            StringContent content = new StringContent("{}");

            HttpResponseMessage response = await this.client.PostAsync(string.Empty, content);

            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        [Fact]
        public async Task HandleMessage_UnknownDescription_ReturnsNotFound()
        {
            StringContent content = new StringContent(@"{""description"":""a message""}");
            this.mockScenarios
                .Setup(s => s.Scenarios)
                .Returns(new ReadOnlyDictionary<string, Scenario>(new Dictionary<string, Scenario>()));

            HttpResponseMessage response = await this.client.PostAsync(string.Empty, content);

            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        [Fact]
        public async Task HandleMessage_ValidInteraction_ReturnsMetadataHeader()
        {
            StringContent content = new StringContent(@"{""description"":""a message""}");
            Func<dynamic> factory = () => new { Foo = "bar" };
            dynamic metadata = new { Key = 42 };

            this.mockScenarios
                .Setup(s => s.Scenarios)
                .Returns(new ReadOnlyDictionary<string, Scenario>(new Dictionary<string, Scenario>
                 {
                     ["a message"] = new Scenario("a message",
                                                  factory,
                                                  metadata,
                                                  new JsonSerializerOptions
                                                  {
                                                      PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                                                  })
                 }));

            HttpResponseMessage response = await this.client.PostAsync(string.Empty, content);

            var headers = response.Headers.GetValues("Pact-Message-Metadata");

            headers.Should().Equal("eyJrZXkiOjQyfQ=="); // this is {"key":42} in base64
        }

        [Fact]
        public async Task HandleMessage_ValidInteraction_ReturnsResponseBody()
        {
            StringContent content = new StringContent(@"{""description"":""a message""}");
            Func<dynamic> factory = () => new { Foo = "bar", Baz = 42 };

            this.mockScenarios
                .Setup(s => s.Scenarios)
                .Returns(new ReadOnlyDictionary<string, Scenario>(new Dictionary<string, Scenario>
                 {
                     ["a message"] = new Scenario("a message",
                                                  factory,
                                                  null,
                                                  new JsonSerializerOptions
                                                  {
                                                      PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                                                  })
                 }));

            HttpResponseMessage response = await this.client.PostAsync(string.Empty, content);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            string body = await response.Content.ReadAsStringAsync();
            body.Should().Be(@"{""foo"":""bar"",""baz"":42}");
        }
    }
}
