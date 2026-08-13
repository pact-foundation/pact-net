using System;
using System.Runtime.InteropServices;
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
        /// Add a comment with a key-value pair to the interaction
        /// </summary>
        /// <param name="key">the comment key</param>
        /// <param name="value">the comment value</param>
        public void WithComment(string key, string value)
            => NativeInterop.SetComment(this.interaction, key, value);

        /// <summary>
        /// Add a text comment to the interaction text comments array
        /// </summary>
        /// <param name="comment">the text comment</param>
        public void WithTextComment(string comment)
            => NativeInterop.AddTextComment(this.interaction, comment);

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
            string body = Marshal.PtrToStringAnsi(pointer);
            NativeInterop.FreeString(pointer);
            return body;
        }
    }
}
