using KleeneStar.Core;
using KleeneStar.Scim.WebScim;
using System;
using System.Linq;
using System.Text;
using WebExpress.WebCore.WebAttribute;
using WebExpress.WebCore.WebEndpoint;
using WebExpress.WebCore.WebMessage;
using WebExpress.WebCore.WebRestApi;

namespace KleeneStar.Scim.WWW.Api._1_.Scim
{
    /// <summary>
    /// The address an identity provider is given: <c>/Users</c>, <c>/Groups</c> and the
    /// descriptions of the server lie below it.
    /// </summary>
    /// <remarks>
    /// The caller is a system, not an account: only the token of a connection counts, never the
    /// sign-in of a browser or a personal access token. WebExpress knows bearer tokens of accounts
    /// only and would refuse this one, so the endpoint is a public one to it
    /// (<see cref="IPublicEndpoint"/>) and <see cref="ScimServer.Handle"/> asks for the token
    /// before anything else, whatever the address.
    /// </remarks>
    [Title("kleenestar.scim:scim.title")]
    [IncludeSubPaths(true)]
    [Cache]
    public sealed class Index : IRestApi, IPublicEndpoint
    {
        /// <summary>
        /// The media type of SCIM (RFC 7644, 8.1).
        /// </summary>
        private const string MediaType = "application/scim+json";

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        public Index()
        {
        }

        /// <summary>
        /// Handles <c>GET</c>: reads resources.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>The answer.</returns>
        [Method(RequestMethod.GET)]
        public IResponse Read(IRequest request)
        {
            return Answer(request, "GET");
        }

        /// <summary>
        /// Handles <c>POST</c>: creates a resource.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>The answer.</returns>
        [Method(RequestMethod.POST)]
        public IResponse Create(IRequest request)
        {
            return Answer(request, "POST");
        }

        /// <summary>
        /// Handles <c>PUT</c>: replaces a resource.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>The answer.</returns>
        [Method(RequestMethod.PUT)]
        public IResponse Replace(IRequest request)
        {
            return Answer(request, "PUT");
        }

        /// <summary>
        /// Handles <c>PATCH</c>: changes attributes of a resource.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>The answer.</returns>
        [Method(RequestMethod.PATCH)]
        public IResponse Change(IRequest request)
        {
            return Answer(request, "PATCH");
        }

        /// <summary>
        /// Handles <c>DELETE</c>: deletes a resource.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>The answer.</returns>
        [Method(RequestMethod.DELETE)]
        public IResponse Delete(IRequest request)
        {
            return Answer(request, "DELETE");
        }

        /// <summary>
        /// Hands a request to the server.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="method">The method.</param>
        /// <returns>The answer.</returns>
        private static IResponse Answer(IRequest request, string method)
        {
            var route = request.EndpointContext?.Route?.PathSegments?.Select(x => x?.ToString()).Count(IsSegment) ?? 0;
            var path = (request.Uri?.PathSegments ?? []).Select(x => x?.ToString()).Where(IsSegment).Skip(route).Select(Uri.UnescapeDataString).ToList();
            var authorization = request.Header?.Authorization;
            var token = string.Equals(authorization?.Type, "bearer", StringComparison.OrdinalIgnoreCase)
                ? authorization.Token ?? authorization.RawData
                : null;

            return Respond(ScimServer.Handle(new ScimRequest
            (
                method,
                path,
                x => request.GetParameter(x)?.Value,
                (request as Request)?.Content ?? [],
                token,
                CoreHub.GetUri<Index>()?.ToString().TrimEnd('/'),
                request.ClientAddress?.ToString()
            )));
        }

        /// <summary>
        /// Determines whether a segment of an address is one, not the slash at its beginning.
        /// </summary>
        /// <param name="segment">The segment.</param>
        /// <returns><see langword="true"/> when it is.</returns>
        private static bool IsSegment(string segment)
        {
            return !string.IsNullOrWhiteSpace(segment) && segment != "/";
        }

        /// <summary>
        /// Turns an answer into a response.
        /// </summary>
        /// <param name="answer">The answer.</param>
        /// <returns>The response.</returns>
        internal static IResponse Respond(ScimAnswer answer)
        {
            Response response = answer.Status switch
            {
                200 => new ResponseOK(),
                201 => new ResponseCreated(),
                204 => new ResponseNoContent(),
                401 => new ResponseUnauthorized(),
                404 => new Unknown(),
                405 => new ResponseMethodNotAllowed(),
                409 => new ResponseConflict(),
                413 => new ResponsePayloadTooLarge(),
                500 => new ResponseInternalServerError(),
                501 => new ResponseNotImplemented(),
                503 => new ResponseServiceUnavailable(),
                _ => new ResponseBadRequest()
            };

            response.Header.CacheControl = "no-store";

            if (answer.Location is not null)
            {
                response.Header.Location = answer.Location;
            }

            if (answer.Status == 503)
            {
                response.Header.AddCustomHeader("Retry-After", "10");
            }

            if (answer.Body is null)
            {
                response.Content = Array.Empty<byte>();

                return response;
            }

            response.Content = Encoding.UTF8.GetBytes(answer.Body.ToJsonString());

            return response.AddHeaderContentType(MediaType);
        }

        /// <summary>
        /// The answer to an address without a resource. WebExpress replaces its own
        /// <see cref="ResponseNotFound"/> by a page for people; a provider expects the error of the
        /// specification.
        /// </summary>
        [StatusCode(404)]
        private sealed class Unknown : Response
        {
            /// <summary>
            /// Initializes a new instance of the class.
            /// </summary>
            public Unknown()
            {
                Reason = "Not Found";
            }
        }
    }
}
