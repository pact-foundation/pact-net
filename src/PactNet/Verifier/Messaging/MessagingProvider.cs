using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using PactNet.Exceptions;
using PactNet.Internal;

namespace PactNet.Verifier.Messaging
{
    /// <summary>
    /// Messaging provider service, which simulates messaging responses in order to verify interactions
    /// </summary>
    internal class MessagingProvider : IMessagingProvider
    {
        private const int MinimumPort = 49152;
        private const int MaximumPort = 65535;

        private static readonly JsonSerializerOptions InteractionSettings = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };

        private readonly PactVerifierConfig config;
        private readonly Thread thread;

        private HttpListener server;
        private JsonSerializerOptions defaultSettings;

        /// <summary>
        /// Scenarios configured for the provider
        /// </summary>
        public IMessageScenarios Scenarios { get; }

        /// <summary>
        /// Initialises a new instance of the <see cref="MessagingProvider"/> class.
        /// </summary>
        /// <param name="config">Verifier config</param>
        /// <param name="scenarios">Message scenarios</param>
        public MessagingProvider(PactVerifierConfig config, IMessageScenarios scenarios)
        {
            this.config = config;
            this.Scenarios = scenarios;
            this.thread = new Thread(this.HandleRequest);
        }

        /// <summary>
        /// Start the provider service
        /// </summary>
        /// <param name="settings">Default JSON serializer settings</param>
        /// <returns>URI of the started service</returns>
        public Uri Start(JsonSerializerOptions settings) => this.Start(settings, null);

        internal Uri Start(JsonSerializerOptions settings, IEnumerable<int> candidatePorts)
        {
            Guard.NotNull(settings, nameof(settings));
            if (!string.Equals(this.config.MessageProviderHost, "127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(this.config.MessageProviderHost, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("The messaging provider host must be 127.0.0.1 or localhost", nameof(this.config.MessageProviderHost));
            }

            this.defaultSettings = settings;

            try
            {
                foreach (int port in candidatePorts ?? FindUnusedPorts())
                {
                    var uri = new UriBuilder("http", this.config.MessageProviderHost, port, "/pact-messages/").Uri;
                    this.config.WriteLine($"Starting messaging provider at {uri}");

                    var listener = new HttpListener();
                    bool started = false;
                    try
                    {
                        listener.Prefixes.Add(uri.AbsoluteUri);
                        if (uri.Host != "localhost")
                        {
                            listener.Prefixes.Add($"http://localhost:{port}/pact-messages/");
                        }

                        listener.Start();
                        started = true;
                    }
                    catch (HttpListenerException e) when (IsAddressInUse(e))
                    {
                        this.config.WriteLine($"Failed to start messaging provider on port {port} as the address is already in use, retrying...");
                        continue;
                    }
                    finally
                    {
                        if (!started)
                        {
                            listener.Close();
                        }
                    }

                    this.server = listener;
                    this.thread.Start();
                    return uri;
                }

                throw new InvalidOperationException("There are no available local ports to start the messaging provider");
            }
            catch (Exception e)
            {
                throw new PactFailureException("Unable to start the internal messaging server", e);
            }
        }

        private static bool IsAddressInUse(HttpListenerException exception)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return exception.ErrorCode == 183 || exception.ErrorCode == 10048;
            }

            // Unix HttpListener also reports duplicate, valid prefixes as HTTP 400.
            return exception.ErrorCode == 400 ||
                   (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && exception.ErrorCode == 98) ||
                   (RuntimeInformation.IsOSPlatform(OSPlatform.OSX) && exception.ErrorCode == 48);
        }

        /// <summary>
        /// Find unused ports on which to host the messaging server
        /// </summary>
        /// <returns>Unused ports</returns>
        private static IEnumerable<int> FindUnusedPorts()
        {
            IPGlobalProperties properties = IPGlobalProperties.GetIPGlobalProperties();

            var used = new HashSet<int>(properties.GetActiveTcpListeners()
                                                  .Concat(properties.GetActiveUdpListeners())
                                                  .Concat(properties.GetActiveTcpConnections().Select(tcp => tcp.LocalEndPoint))
                                                  .Select(l => l.Port));

            return Enumerable.Range(MinimumPort, MaximumPort - MinimumPort + 1)
                             .Where(port => !used.Contains(port));
        }

        /// <summary>
        /// Handle an incoming request from the Pact Core messaging driver
        /// </summary>
        private void HandleRequest()
        {
            this.config.WriteLine("Messaging provider successfully started");

            while (this.server.IsListening)
            {
                HttpListenerContext context;

                try
                {
                    context = this.server.GetContext();
                }
                catch (HttpListenerException)
                {
                    // this thread blocks waiting for the next request, and if the server stops then this exception is raised
                    break;
                }

                if (!string.Equals(context.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
                {
                    this.NotAllowedResponse(context, $"WARNING: received messaging request with incorrect method: {context.Request.HttpMethod}");
                    continue;
                }

                MessageInteraction interaction;

                try
                {
                    var reader = new StreamReader(context.Request.InputStream);
                    string body = reader.ReadToEnd();
                    interaction = JsonSerializer.Deserialize<MessageInteraction>(body, InteractionSettings);

                    if (string.IsNullOrWhiteSpace(interaction.Description))
                    {
                        this.BadRequestResponse(context, $"ERROR: The interaction had no description. Request body: {body}");
                        continue;
                    }
                }
                catch (Exception e)
                {
                    this.ErrorResponse(context, $"ERROR: Unable to read message interaction body: {e}");
                    continue;
                }

                this.HandleInteraction(context, interaction);
            }
        }

        /// <summary>
        /// Handle an interaction request
        /// </summary>
        /// <param name="context">HTTP context</param>
        /// <param name="interaction">Interaction</param>
        private void HandleInteraction(HttpListenerContext context, MessageInteraction interaction)
        {
            try
            {
                this.config.WriteLine($"Simulating message with description: {interaction.Description}");

                if (!this.Scenarios.Scenarios.TryGetValue(interaction.Description, out Scenario scenario))
                {
                    this.NotFoundResponse(context, $"WARNING: An interaction was not found for description: {interaction.Description}");
                    return;
                }

                JsonSerializerOptions settings = scenario.JsonSettings ?? this.defaultSettings;

                if (scenario.Metadata != null)
                {
                    string stringifyMetadata = JsonSerializer.Serialize(scenario.Metadata, settings);
                    string metadataBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(stringifyMetadata));
                    context.Response.AddHeader("Pact-Message-Metadata", metadataBase64);

                    this.config.WriteLine($"Metadata: {stringifyMetadata}");
                }

                dynamic content = scenario.Invoke();
                string response = JsonSerializer.Serialize(content, settings);
                this.OkResponse(context, response);

                this.config.WriteLine($"Successfully simulated message with description: {interaction.Description}");
            }
            catch (Exception e)
            {
                this.ErrorResponse(context, $"ERROR: Error handling message interaction: {e}");
            }
        }

        /// <summary>
        /// Send a 400 Bad Request response
        /// </summary>
        /// <param name="context">HTTP context</param>
        /// <param name="message">Error message</param>
        private void BadRequestResponse(HttpListenerContext context, string message)
            => this.WriteOutput(context.Response, HttpStatusCode.BadRequest, message, "text/plain");

        /// <summary>
        /// Send a 404 Not Found response
        /// </summary>
        /// <param name="context">HTTP context</param>
        /// <param name="message">Error message</param>
        private void NotFoundResponse(HttpListenerContext context, string message)
            => this.WriteOutput(context.Response, HttpStatusCode.NotFound, message, "text/plain");

        /// <summary>
        /// Send a 405 Not Allowed response
        /// </summary>
        /// <param name="context">HTTP context</param>
        /// <param name="message">Error message</param>
        private void NotAllowedResponse(HttpListenerContext context, string message)
            => this.WriteOutput(context.Response, HttpStatusCode.MethodNotAllowed, message, "text/plain");

        /// <summary>
        /// Send a 500 Internal Server Error response
        /// </summary>
        /// <param name="context">HTTP context</param>
        /// <param name="message">Error message</param>
        private void ErrorResponse(HttpListenerContext context, string message)
            => this.WriteOutput(context.Response, HttpStatusCode.InternalServerError, message, "text/plain");

        /// <summary>
        /// Send a 200 OK response
        /// </summary>
        /// <param name="context">HTTP context</param>
        /// <param name="message">Response body</param>
        private void OkResponse(HttpListenerContext context, string message)
            => this.WriteOutput(context.Response, HttpStatusCode.OK, message, "application/json");

        /// <summary>
        /// Write the response
        /// </summary>
        /// <param name="response">Response context</param>
        /// <param name="status">Status code</param>
        /// <param name="body">Response body</param>
        /// <param name="contentType">Content type</param>
        private void WriteOutput(HttpListenerResponse response, HttpStatusCode status, string body, string contentType)
        {
            this.config.WriteLine($"Body: {body}");

            try
            {
                response.StatusCode = (int)status;

                byte[] bytes = Encoding.UTF8.GetBytes(body);

                response.ContentType = contentType;
                response.ContentLength64 = bytes.Length;

                response.OutputStream.Write(bytes, 0, bytes.Length);
                response.OutputStream.Close();
            }
            catch (Exception e)
            {
                this.config.WriteLine($"ERROR: Unable to write response body: {e}");
            }
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            GC.SuppressFinalize(this);

            try
            {
                this.server?.Stop();
                this.server?.Close();
            }
            catch
            {
                // ignore - we're shutting down anyway
            }
        }
    }
}
