![KleeneStar](https://raw.githubusercontent.com/kleenestar-project/.github/main/docs/assets/img/banner.png)

# KleeneStar.Scim - Accounts from an Identity Provider

**KleeneStar.Scim** is an optional plugin that lets an identity provider maintain the accounts and groups of **KleeneStar** through [SCIM 2.0](https://www.rfc-editor.org/info/rfc7644). Whoever joins has an account, whoever changes department has the new one, and whoever leaves is out.

## What It Offers

- **Accounts** - the provider creates, changes and disables them, with name, e-mail address, position, department and personnel number.
- **Disabling that takes effect** - with the account its sessions and access tokens end at once, and they stay void when it is activated again.
- **Groups** - the provider maintains their members; what a group may do is decided in **KleeneStar**.
- **Clear limits** - a provider reaches the accounts of its own sign-in source and the groups it created, never internal accounts or the administrators.
- **Several providers** - each one with an access token of its own.
- **Traceable** - every change stands in the audit log under the name of the connection.

## Connecting a Provider

1. Set up the sign-in source of the provider, for example OpenID Connect under the key `entra`.
2. Add a connection of the same key to `settings/kleenestar.scim.settings.json` and hand its token over by the environment, then restart:

```
WEBEXPRESS_Plugins__kleenestar.scim__Connections__entra__AccessToken=<at least 32 random characters>
```

3. Enter the address and the token at the provider:

```
https://<installation>/kleenestar/kleenestar.scim/api/1/scim
```

*Settings → SCIM* shows the address and whether each connection is ready. `docs/kleenestar.scim.md` describes the attributes and the setup of Microsoft Entra ID, Okta and Keycloak.

## For Developers

| Path                                    | Content
|-----------------------------------------|--------------------------------------------------------------
| `src/KleeneStar.Scim/WebScim`           | Protocol (`ScimServer`), filter, patch, accounts, groups, settings
| `src/KleeneStar.Scim/WWW`               | The endpoint and the settings page
| `src/KleeneStar.Scim.Test`              | Tests against an in-memory database
| `docs/kleenestar.scim.md`               | Concept and behaviour in detail

The plugin references **KleeneStar.Core** by relative path, so the repositories are cloned side by side.

```
dotnet build KleeneStar.Scim/src/KleeneStar.Scim.Test
KleeneStar.Scim/src/KleeneStar.Scim.Test/bin/Debug/net11.0/KleeneStar.Scim.Test.exe
```

## Legal & Licensing

**KleeneStar.Scim** is released under the `MIT License`, a permissive open-source license that allows reuse, modification, and distribution with minimal restrictions. You're free to use **KleeneStar** in personal, academic, or commercial projects, just include the original copyright notice.

The system is designed to be GDPR-compliant:
- No tracking
- No monetization
- No hidden dependencies
- Full transparency and infrastructure control

**KleeneStar** respects your data and your autonomy. It's built for clarity, not surveillance.

## Contributing

We welcome contributions in many areas:
- Tests with further identity providers
- Documentation and onboarding flows

Feel free to fork the repository, open issues, or submit pull requests. For larger contributions, please reach out via kleenestar.project@gmail.com.

# AI transparency notice

Parts of this software, its documentation, and its assets were created with the assistance of AI-based tools, including large language models. AI-assisted contributions are reviewed by the project maintainer before they are included.

---

Become part of the **KleeneStar** community and contribute to a modular, open-source future.
