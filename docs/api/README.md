# MIM Assistant API (vendor specification)

The file [assistant.html](assistant.html) is the specification of the MIM Assistant web API, supplied by the MIM
vendor (version 7.4). It is a byte-for-byte copy of `docs/api/assistant.html` in the repository, and it opens in the
browser without any server. It does need internet access, though: the page loads the Redoc viewer script and its web
fonts from a CDN, so on a machine without internet access it does not render. (Every other page of the documentation
site works offline.) `assistant.yaml` in the same folder is the machine-readable source of that page; it stays in
the repository and is not part of the documentation site.

This specification describes **MIM's** API, which the service calls over HTTPS. It is not an API that this service
offers: the service has no web interface of its own. For the code of this service, see the
[API reference](api/index.html) generated from its XML comments.

## Where this service uses it

The service uses five endpoints of the specification. The [architecture](../guide/architecture.md#mim-assistant-api-calls)
page lists each call, the part of the code that makes it, and how replies are classified. The behaviour found while
testing against a real MIM server, which the specification does not describe, is in
[known limitations](../guide/known-limitations.md#known-behaviour).
