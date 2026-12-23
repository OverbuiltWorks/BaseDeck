# Code signing

State: **the downloads are not signed.** Everything below is prepared and switched off. The first public release goes out unsigned, because the free service for open source projects, [SignPath Foundation](https://signpath.org), wants to see that people already use a project.

## What is prepared

- `tools\Make-Release.ps1` works in three stages, so that signing fits in between: the program's own two files (`BaseDeck.exe`, `BaseDeck.dll`) first, then the setup files made around them. The other files are .NET and carry Microsoft's signature already.
- `.github/workflows/release.yml` hands over the files, waits up to an hour for each approval, checks that what came back is signed and has the right version, and goes on. It does so only if the repository variable `SIGNPATH_ENABLED` is `true`.
- `.signpath/program.xml` and `.signpath/setup.xml` say which files may be signed: only those named BaseDeck, only in the version of the tag.
- Name, publisher and version of both files come from `src/Directory.Build.props`. The version has no commit in it, or SignPath's check would fail.

None of this has run yet. The two XML files were checked against SignPath's schema, but not by SignPath itself.

## Steps for the owner

1. Turn on two-factor sign-in on GitHub. SignPath asks for it.
2. Publish a release or two unsigned, and collect real links: reviews, forum threads, download numbers. Without them the application will probably be declined.
3. Put the section "Code signing policy" below into the README and the web page. Add the line `[Code signing policy](https://github.com/OverbuiltWorks/BaseDeck#code-signing-policy)` to the text of the published releases by hand, and add the same line to the notes in `.github/workflows/release.yml` from then on.
4. Apply at https://signpath.org/apply.html with the answers below.
5. After they accept, in SignPath:
   - Add the predefined trusted build system "GitHub.com" and link it to the project. Install the [SignPath GitHub app](https://github.com/apps/signpath) for this repository.
   - Add two artifact configurations with the short names `program` and `setup`, and paste the two XML files.
   - Check that the signing policy is called `release-signing`, and that you are its approver.
   - Make an API token for a user who may submit to that policy.
6. In the GitHub repository, under Settings > Secrets and variables > Actions:
   - Secret `SIGNPATH_API_TOKEN`: the token.
   - Variable `SIGNPATH_ORGANIZATION_ID`: the ID from SignPath.
   - Variable `SIGNPATH_PROJECT`: the project's short name in SignPath.
   - Variable `SIGNPATH_ENABLED`: `true`.
7. Push the next tag. Approve in SignPath twice: the program, and about ten minutes later the setup files.
8. In the README, replace "The program isn't signed yet" with the wording of the policy.

A new certificate has no reputation either. Windows may still warn about the first signed downloads.

## Answers for the application form

| Field | Answer |
|---|---|
| Project name | BaseDeck |
| Repository URL | https://github.com/OverbuiltWorks/BaseDeck |
| Homepage URL | https://overbuiltworks.com |
| Download URL | https://github.com/OverbuiltWorks/BaseDeck/releases |
| Privacy policy URL | https://github.com/OverbuiltWorks/BaseDeck/blob/main/docs/privacy.md |
| Wikipedia URL | leave empty |
| Tagline | Small open source control app for the SteelSeries Arctis Nova Pro Wireless: hardware equalizer, noise control, battery and volume. |
| Category | Audio |
| Description | BaseDeck controls the headset's base station over USB: its hardware equalizer, noise cancelling, microphone, battery and volume. It is a small native Windows app without an account, tracking, advertising, drivers or administrator rights. It only sends known commands within checked ranges, never touches the firmware, and backs up the headset's settings before the first change. |
| Reputation | Real links only: reviews, forum threads, download numbers |
| Maintainer type | Individual maintainer(s) |
| Build system | GitHub Actions |
| First name, last name, e-mail | Yours. They become the SignPath account |
| Company name | leave empty |
| How did you find us | As it was |
| Code of conduct | Read it, then agree: the certificate is in their name and can be revoked |
| Marketing messages | leave off |

## Text for the README and the download page

While applying, put "Applied for, not in use yet." in front.

```markdown
## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- Authors, committers and reviewers: [OverbuiltWorks](https://github.com/OverbuiltWorks)
- Approver: [OverbuiltWorks](https://github.com/OverbuiltWorks)

Privacy policy: This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.
```

That last sentence is one of their conditions. It stays true only as long as the app connects to the internet for nothing but what the user asks for.
