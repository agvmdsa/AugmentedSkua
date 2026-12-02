<div align="center">

![Skua Icon](./SkuaIcon.ico)

# AugmentedSkua

An unofficial fork of [Skua](https://github.com/auqw/Skua), the AQW bot client.

## [Usage](./usage.md) | [Credits](#credits) | [Build Guide](./BUILD.md) | [Upstream Skua](https://github.com/auqw/Skua)

</div>

## About this fork

AugmentedSkua is a fork of [auqw/Skua](https://github.com/auqw/Skua), maintained by [agvmdsa](https://github.com/agvmdsa). It is based on the upstream `master` branch at the time of forking, which was Skua version 1.4.6.0.

This is **not** the official Skua. It is not affiliated with or endorsed by the Skua developers, nor by Artix Entertainment or AdventureQuest Worlds. For the official client, issues and community, please go to the [upstream project](https://github.com/auqw/Skua).

The fork is at an early stage. There is no release yet; you can build it from source by following the [Build Guide](./BUILD.md).

## What is different in this fork

- **SkuaLink themes.** Two new built-in themes, SkuaLink Light (parchment) and SkuaLink Dark (plum), in the Themes tab of the Manager and in Options > Application Themes of the client. The original themes (Skua, RBot, Grimoire, Purple and Phonk) are unchanged.

Apart from these themes and this README, the code matches upstream Skua 1.4.6.0.

**Planned, not released yet:**

- A tab that tracks dailies, weeklies and ultras.

## Credits

All the credit for Skua goes to its original authors. This fork exists only because of their work.

Skua is the successor to [RBot](https://github.com/rodit/RBot) (originally made by "[rodit](https://github.com/rodit)"), now remade and rebranded by [BrenoHenrike](https://github.com/BrenoHenrike/), with the help of Lord Exelot, and a handful of scripters.

### Contributors

- **Breno Henrike**, the artist of Skua.
- **SharpTheNightmare**, Lead Developer from 1.2.4.0-Current.
- **Lord Exelot**, Ex scripts manager.
- **Tato**, the current scripts manager and Skua Discord owner.
- **Skua Heroes**, the script makers and helpers.
- **Boaters** are the ones who sail overnight using Skua and help the Skua team to improve, thanks to their feedback and suggestions **which is you**.

The contributors of the upstream repository are listed at <https://github.com/auqw/Skua/graphs/contributors>. All original code belongs to its authors.

### Support the original Skua developers

The links below are for the original Skua project and its developers, not for this fork.

#### [Skua Discord](https://discord.com/invite/CKKbk2zr3p) Join the community and get help with Skua

#### For questions or help, go to the [#skua-help](https://discord.com/channels/1090693457586176013/1090741396970938399) channel

### Skua Developers

Skua developers need your support to improve Skua. You can donate or sponsor us by clicking the PayPal link below. Thank you for your support.

#### purple/SharpTheNightmare (Current Dev)

- [Ko-Fi](https://ko-fi.com/sharpthenightmare)
- ETH: `0xd66fb89f503c9c14093479178d817c9e87d7c0de`

#### [Breno Henrike's PayPal (Inactive) (Creator)](https://www.paypal.com/donate?hosted_button_id=QVQ4Q7XSH9VBY)

#### [Lord Exelot's PayPal (Inactive) (Brief work on Skua, Ex Scripts Manager)](https://www.paypal.me/LordExelot)

## License

Upstream Skua does not publish a licence file. This fork keeps the original attribution and history intact, and the rights in the original code remain with its authors. If you are an author and want anything changed or removed, please open an issue on [this repository](https://github.com/agvmdsa/AugmentedSkua/issues).

## Inherited from upstream Skua

The sections below describe upstream Skua and are kept as written there, except the data-collection note, which was checked against this fork's code.

### Does this fork collect data online?

Upstream Skua's README describes anonymous usage statistics (an auto-generated number, the scripts run and their start and stop times). The source code of this fork contains no code for that: it has no data-collection settings, no consent options and no endpoint to send them to. The network requests it makes go to GitHub (checking updates, scripts, the About text, changelogs and goals, and the GitHub sign-in) and to the AQW servers (the game and its map files). This was checked by reading the code at the time of the fork; it is not a promise about future changes.

### For Account Manager

Your **Account Info** will be stored only in your **appdata** and never shown anywhere, nor in a text file. We **DO NOT** store it online because we intended to make an account manager with **no database**.

### Some examples of the types of scripts Skua has

- **Story scripts** found in the `Story` folder.
- **Merge scripts** found in the `Other > MergeShops` folder.
- **Farming scripts** found in the `Farm` folder. These include, but are not limited to, Gold, Experience, Class Points, and Reputation.
- **Faction-specific** (nation/legion/etc) can be found in their respective folders.
- Specific tools such as **Butler** (a follow and kill [doesn't support quests]), "ChooseBestGear" (a script that will look at your inv, and equip the appropriate setting for the race type you select.), BuyOut ( will either buy **all/non-ac/ac** (will prompt due to ACs) from a specified shop)
- **Core Script Files** are not meant to be run.
- **0ScriptName.cs** are basically "Do everything required for this script."
- If you wanted to have a new farming script that doesn't exist, though, please request it
in the Discord
