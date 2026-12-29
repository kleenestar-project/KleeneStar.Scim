![KleeneStar](https://raw.githubusercontent.com/kleenestar-project/.github/main/docs/assets/img/banner.png)

# KleeneStar SCIM Server

The plugin `KleeneStar.Scim` is a SCIM 2.0 service provider ([RFC 7643](https://www.rfc-editor.org/info/rfc7643), [RFC 7644](https://www.rfc-editor.org/info/rfc7644)). An identity provider (Microsoft Entra ID, Okta, Keycloak with an extension) calls it to create, change and disable accounts and to maintain groups. KleeneStar never calls the provider. Signing in is not part of SCIM: that is the matter of the authentication source the accounts belong to (`KleeneStar.Core/docs/kleenestar.authentication.md`).

## Connections

A **connection** is one identity provider. It has the **key of its authentication source**, so the accounts it creates are those the source signs in, and an access token of its own:

```json
"Plugins": {
  "kleenestar.scim": {
    "MaxResults": 200,
    "Connections": {
      "entra": { "SubjectFromExternalId": false }
    }
  }
}
```

```
WEBEXPRESS_Plugins__kleenestar.scim__Connections__entra__AccessToken=<at least 32 random characters>
```

|Key                     |Default |Meaning
|------------------------|--------|-------------------------------------------------------------------------------
|`MaxResults`            |`200`   |The most resources of one answer (1 to 1000)
|`AccessToken`           |        |What the provider presents as `Authorization: Bearer`; at least 32 characters
|`SubjectFromExternalId` |`false` |Takes the `externalId` as the subject the sign-in names (see *Signing in*)

Without a connection the address answers `404`. A connection is not used, and *Settings → SCIM* and the log say why, when its key is `local`, its token is missing or short, or two connections have the same token. A change needs a restart. The settings page shows the address and the connections, never a token.

The provider is given the address `https://<installation>/kleenestar/kleenestar.scim/api/1/scim` and the token. The token is a credential of the installation: whoever has it can disable every account of the source. It belongs on https.

## Who is calling

Only the token of a connection counts. A personal access token or the session of a browser is refused with `401`, also that of an administrator. Tokens are compared by their hashes in constant time; a refused one is logged with the address it came from.

## What a connection reaches

|Resource                                        |Reach
|------------------------------------------------|------------------------------------------------------------------------------
|Accounts of its source                          |Read and changed, also those an administrator or a first sign-in created
|Internal accounts, accounts of other sources    |Unknown (`404`), never listed, no member of its groups (`400`)
|Groups it created                               |Read and changed
|Every other group, the administrators above all |Unknown (`404`); a group of the same name is refused (`409`), not taken over

What a group may do is granted in KleeneStar, so a provider moves people between permissions an administrator attached to its groups, and cannot attach any.

**A user name or an e-mail address that is taken** (either of them as either of another account, because both sign in) is refused with `409 uniqueness`. So a person whose address an internal account already has is not created a second time, and accounts cannot share a mailbox address. Only a value that changes is judged: an account whose address was taken otherwise can still be disabled. An account KleeneStar already has is handed over on purpose: an administrator changes its authentication source to that of the connection, and the next attempt of the provider takes it over. Taking it over by its name alone would let a provider become the administrator by creating `admin`.

## Accounts

|SCIM                                         |Account              |Remark
|---------------------------------------------|---------------------|--------------------------------------------------------------
|`userName`                                   |User name            |Required, at most 64 characters, no blank and none of `, ; : / \`
|`displayName`, `name`                        |Name                 |`displayName` first, then `name.formatted`, then given and family name
|`emails`                                     |E-mail address       |The primary one, else that of type `work`, else the first
|`phoneNumbers`                               |Phone                |As above
|`title`                                      |Position             |
|`active`                                     |State                |See below
|`externalId`                                 |`ScimLink.ExternalId`|Exact, unique within the connection
|`…enterprise:2.0:User` `department`, `costCenter`, `employeeNumber`|Department, cost center, personnel number|
|`groups`                                     |Memberships          |Read only; the groups of the connection
|`password` and everything else               |                     |Accepted and dropped

- **`PUT` leaves what it does not mention.** RFC 7644 allows either; clearing would erase what a provider was never asked to send. An explicit `null` clears. Without `active` the state stays.
- The name follows given and family name as long as it is made of them; a name chosen otherwise stays until the provider sends a `displayName`.
- A request that changes nothing writes nothing, and nothing appears in the audit log.

### Disabling

`active: false` sets the account to `Disabled`, whatever the spelling (`PUT`, `PATCH` with or without a path, `"False"` as a text). With the same write

1. the account is refused on every request and every way to sign in,
2. its sessions are ended and its personal access tokens revoked, and
3. `Identity.CredentialsRevoked` marks the moment: every sign-in and every token begun before it stays void **also after the account is active again**, whether a list knew it or not.

This is the core's rule for every account that leaves `Active`, whoever changes the state (`IdentityManager.Update`); the plugin adds nothing of its own. `active: true` lets the person sign in anew.

A state an administrator set to `Locked` is not the provider's to lift: `active` reads `false` and `active: true` changes nothing.

### Deleting

`DELETE` never removes an account, since its work refers to it. The account is disabled as above, leaves the groups of the connection, and is unknown to the provider from then on (`404`). Creating it again with the same `externalId` brings it back; another person who is given the same user name gets an account of their own, and the former one loses the name. While it is deleted its user name and address are free, so it does not come back (`409`) as long as somebody else has one of them.

### Moving to another source

An administrator who changes the authentication source of an account takes it out of the provider's reach, whether the provider had deleted it or not: the link goes with the change, and neither the `externalId` nor the user name leads to the account any more. Handed back, it is taken over like any other account of the source.

## Groups

`displayName` (at most 64 characters, unique in the installation), `externalId` and `members`. Members are accounts of the connection; groups in groups are refused. `PUT` states the members completely: a list that is missing or empty takes everybody out. Members an administrator added from another source are neither shown to the provider nor taken out by it. `DELETE` removes the group.

## Protocol

|Address                                                |Methods
|-------------------------------------------------------|----------------------------------
|`/Users`, `/Groups`                                    |`GET`, `POST`
|`/Users/{id}`, `/Groups/{id}`                          |`GET`, `PUT`, `PATCH`, `DELETE`
|`/ServiceProviderConfig`, `/ResourceTypes`, `/Schemas` |`GET`
|`/Bulk`, `/Me`, `/.search`                             |`501`

- `filter` knows every operator, junction and value path of the specification; an attribute nobody knows matches nothing, a text that is no filter is refused. Equality on `userName`, `externalId`, `displayName` and `id` narrows before anything is read.
- `startIndex`, `count`, `attributes` and `excludedAttributes` work as specified; the order is that of the names and lasts. `sortBy` is ignored, there are no ETags.
- A request is judged before anything is written; a refused one changes nothing, and a `PATCH` is applied as a whole or not at all. That of an account answers `200` with the account, that of a group `204`, unless `attributes` asks for a body.
- Errors have the form of the specification, with `scimType` and a sentence naming the reason. An unexpected failure answers `500` without details; they are in the log.
- Bodies have at most 4 MB (`413`).

Changes run one at a time, across replicas under the cluster lock `kleenestar.scim.write` (`503` with `Retry-After` after 20 seconds), because whether a name is free is asked before it is taken.

## Signing in

An account created through SCIM has no password. For the first sign-in through OpenID Connect the core looks for the account of the source that has the subject, then for one without a subject whose e-mail address the source vouches for. Two ways lead there:

- **`SubjectFromExternalId: false`** (default): the first sign-in binds the account by its verified e-mail address. Microsoft Entra ID needs this way, since the `sub` of its sign-ins is no `externalId`.
- **`SubjectFromExternalId: true`**: the `externalId` is the subject, and the first sign-in finds the account whatever its address. It fits providers that send the same id on both ways, such as Okta and Keycloak. An `externalId` that is removed or replaced no longer signs in to the account; without a new one the next sign-in binds it by its verified e-mail address, as above. A subject that a sign-in bound stays.

## Audit

Every change is recorded with the origin *external* and the agent `scim:<connection>`: the account with its attributes and state, the group, each member that came or went, and the sessions and tokens that ended.

## Not together with LDAP

One source is maintained either by the synchronization of `KleeneStar.Ldap` or by SCIM. The synchronization disables accounts its directory does not know, which would undo what the provider does.

## Setting up providers

- **Microsoft Entra ID**: an enterprise application with *Provisioning → Automatic*, the address as *Tenant URL* and the token as *Secret token*. `userPrincipalName` is mapped to `userName` and has to fit into 64 characters.
- **Okta**: an application with SCIM 2.0, *HTTP Header* authentication, unique identifier `userName`. *Create Users*, *Update User Attributes* and *Deactivate Users* on.
- **Keycloak** sends no SCIM of its own; its realm needs an extension that does. Its SCIM API works the other way round.

## Data

`ScimLink` keeps, per connection, the `externalId`, given and family name and the deletion of an account, or the `externalId` of a group. Which source an account belongs to stands in `Identity.AuthenticationSource` alone; a link counts only while that is the source of its connection. The table is left out of workspace exports.

## Tests

`KleeneStar.Scim.Test` plays the requests of Entra ID, Okta and a Keycloak extension as they are documented (`UnitTestScimProviders`), next to filters, accounts, groups and the protocol. That sessions and tokens end is tested in the core (`UnitTestCredentialRevocation`).
