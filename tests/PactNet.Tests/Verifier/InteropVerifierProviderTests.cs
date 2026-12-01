using System;
using System.IO;
using System.Net;
using System.Net.Http;
using FluentAssertions;
using FluentAssertions.Extensions;
using PactNet.Exceptions;
using PactNet.Output.Xunit;
using PactNet.Verifier;
using Xunit;
using Xunit.Abstractions;

namespace PactNet.Tests.Verifier
{
    public class InteropVerifierProviderTests
    {
        private readonly ITestOutputHelper output;

        public InteropVerifierProviderTests(ITestOutputHelper output)
        {
            this.output = output;
        }

        [Fact]
        public void HappyPathIntegrationTest()
        {
            using var provider = new InteropVerifierProvider(new PactVerifierConfig
            {
                LogLevel = PactLogLevel.Trace,
                Outputters = new[] { new XunitOutput(this.output) }
            });

            provider.Initialise();
            provider.SetProviderInfo("integration-test", "http", "localhost", 12684, "/path");
            provider.SetProviderState(new Uri("http://localhost:12684/provider-state"), false, true);
            provider.SetConsumerFilters(new[] { "consumer" });
            provider.SetVerificationOptions(false, TimeSpan.FromMilliseconds(100));
            provider.SetPublishOptions("1.2.3", new Uri("https://ci.example.org/builds/12345"), new[] { "tags" }, "branch");
            provider.SetFilterInfo("description", "state", false);
            provider.AddCustomHeader("Authorization", "Bearer abcdef1234567890");

            provider.AddFileSource(new FileInfo("data/v2-consumer-integration.json"));
            provider.AddDirectorySource(new DirectoryInfo("data"));
            provider.AddUrlSource(new Uri("http://example.org/file.json"), "user", "pass", "token");
            provider.AddBrokerSource(new Uri("http://broker.example.org"),
                                     "user",
                                     "pass",
                                     "token",
                                     false,
                                     14.February(2021),
                                     new[] { "tag" },
                                     "main",
                                     new[] { @"{""branch"":""main""}" },
                                     new[] { "consumer-tag" });
            provider.SetNoPactsIsError(true);

            Action action = () => provider.Execute();

            action.Should().Throw<PactVerificationFailedException>();
        }

        [Fact]
        [Trait("Issue", "https://github.com/pact-foundation/pact-net/issues/376")]
        public void SetPublishOptions_NoBuildUri_IsValid()
        {
            using var provider = new InteropVerifierProvider(new PactVerifierConfig
            {
                LogLevel = PactLogLevel.Trace,
                Outputters = new[] { new XunitOutput(this.output) }
            });

            provider.Initialise();
            provider.SetProviderInfo("integration-test", "http", "localhost", 12684, "/path");
            provider.SetPublishOptions("1.2.3", null, new[] { "tags" }, "branch");
            provider.AddFileSource(new FileInfo("data/v2-consumer-integration.json"));

            Action action = () => provider.Execute();

            action.Should().Throw<PactVerificationFailedException>();
        }

        [Fact]
        public void SetNoPactsIsError_WhenNotInitialised_Throws()
        {
            using var provider = new InteropVerifierProvider(new PactVerifierConfig());

            Action action = () => provider.SetNoPactsIsError(false);

            action.Should().Throw<PactFailureException>()
                  .WithMessage("Unable to configure no-pacts error handling:*");
        }

        [Theory]
        [InlineData(null, false, true)]
        [InlineData(true, false, true)]
        [InlineData(false, false, false)]
        [InlineData(false, true, true)]
        public void BrokerVerification_RespectsNoPactsIsError(bool? isError, bool brokerError, bool expectFailure)
        {
            string pactDir = Path.Combine(Path.GetTempPath(), $"pact-net-broker-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(pactDir);

            try
            {
                IPactBuilderV3 broker = Pact.V3("Verifier", "EmptyBroker", new PactConfig { PactDir = pactDir })
                                            .WithHttpInteractions();

                broker.UponReceiving("a request for broker links")
                      .WithRequest(HttpMethod.Get, "/")
                      .WillRespond()
                      .WithStatus(HttpStatusCode.OK)
                      .WithBody(@"{""_links"":{""pb:provider-pacts-for-verification"":{""href"":""/pacts/provider/{provider}/for-verification"",""templated"":true}}}", "application/hal+json");

                broker.UponReceiving("a request for verification links")
                      .WithRequest(HttpMethod.Get, "/pacts/provider/no-pacts-provider/for-verification")
                      .WillRespond()
                      .WithStatus(HttpStatusCode.OK)
                      .WithBody(@"{""_links"":{""self"":{""href"":""/pacts/provider/no-pacts-provider/for-verification""}}}", "application/hal+json");

                broker.UponReceiving("a request for pacts to verify")
                      .WithRequest(HttpMethod.Post, "/pacts/provider/no-pacts-provider/for-verification")
                      .WillRespond()
                      .WithStatus(brokerError ? HttpStatusCode.BadRequest : HttpStatusCode.OK)
                      .WithBody(brokerError ? @"{""errors"":[""Invalid request""]}" : @"{""_embedded"":{""pacts"":[]}}",
                                "application/hal+json");

                broker.Verify(context =>
                {
                    using var verifier = new PactVerifier("no-pacts-provider", new PactVerifierConfig
                    {
                        Outputters = new[] { new XunitOutput(this.output) }
                    });

                    Action verify = () => verifier.WithHttpEndpoint(new Uri("http://localhost:1234"))
                                                  .WithPactBrokerSource(context.MockServerUri, options =>
                                                  {
                                                      if (isError.HasValue)
                                                      {
                                                          options.NoPactsIsError(isError.Value);
                                                      }
                                                  })
                                                  .Verify();

                    if (expectFailure)
                    {
                        verify.Should().Throw<PactVerificationFailedException>();
                    }
                    else
                    {
                        verify.Should().NotThrow();
                    }
                });
            }
            finally
            {
                Directory.Delete(pactDir, true);
            }
        }
    }
}
