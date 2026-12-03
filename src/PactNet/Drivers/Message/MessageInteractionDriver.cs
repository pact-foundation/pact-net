using System;
using System.Runtime.InteropServices;
using System.Text.Json;
using PactNet.Interop;

namespace PactNet.Drivers.Message
{
    /// <summary>
    /// Driver for asynchronous message interactions
    /// </summary>
    internal class MessageInteractionDriver : AbstractPactDriver, IMessageInteractionDriver
    {
        private readonly InteractionHandle interaction;

        /// <summary>
        /// Initialises a new instance of the <see cref="MessageInteractionDriver"/> class.
        /// </summary>
        /// <param name="pact">Pact handle</param>
        /// <param name="interaction">Interaction handle</param>
        internal MessageInteractionDriver(PactHandle pact, InteractionHandle interaction) : base(pact)
        {
            this.interaction = interaction;
        }

        /// <summary>
        /// Add a provider state to the interaction
        /// </summary>
        /// <param name="description">Provider state description</param>
        public void Given(string description)
            => NativeInterop.Given(this.interaction, description).CheckInteropSuccess();

        /// <summary>
        /// Add a provider state with a parameter to the interaction
        /// </summary>
        /// <param name="description">Provider state description</param>
        /// <param name="name">Parameter name</param>
        /// <param name="value">Parameter value</param>
        public void GivenWithParam(string description, string name, string value)
            => NativeInterop.GivenWithParam(this.interaction, description, name, value).CheckInteropSuccess();

        /// <summary>
        /// Set the description of the message interaction
        /// </summary>
        /// <param name="description">message description</param>
        public void ExpectsToReceive(string description)
            => NativeInterop.MessageExpectsToReceive(this.interaction, description);

        /// <summary>
        /// Set the metadata of the message
        /// </summary>
        /// <param name="key">the key</param>
        /// <param name="value">the value</param>
        public void WithMetadata(string key, string value)
            => NativeInterop.MessageWithMetadata(this.interaction, key, value);

        /// <summary>
        /// Add a reference to an external resource, e.g. an AsyncAPI operation, to the interaction
        /// </summary>
        /// <param name="group">Reference group, e.g. the name of the external specification</param>
        /// <param name="name">Reference name, e.g. operationId</param>
        /// <param name="value">Reference value</param>
        /// <remarks>
        /// The FFI parses the value as JSON, so it is encoded to preserve string values such as "123".
        /// </remarks>
        public void AddReference(string group, string name, string value)
            => NativeInterop.AddInteractionReference(this.interaction, group, name, JsonSerializer.Serialize(value)).CheckInteropSuccess();

        /// <summary>
        /// Set the contents of the message
        /// </summary>
        /// <param name="contentType">the content type</param>
        /// <param name="body">the body of the message</param>
        /// <param name="size">the size of the message</param>
        public void WithContents(string contentType, string body, uint size)
            => NativeInterop.MessageWithContents(this.interaction, contentType, body, new UIntPtr(0));

        /// <summary>
        /// Returns the message without the matchers
        /// </summary>
        /// <returns>Reified message</returns>
        public string Reify()
        {
            IntPtr pointer = NativeInterop.MessageReify(this.interaction);
            try
            {
                return Marshal.PtrToStringAnsi(pointer);
            }
            finally
            {
                NativeInterop.FreeString(pointer);
            }
        }
    }
}
