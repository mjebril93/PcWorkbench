# Code signing policy

**Status: applying.** PcWorkbench releases aren't signed yet. Once SignPath Foundation accepts the project: free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- **What gets signed:** only `PcWorkbench.exe`, built by [GitHub Actions](../.github/workflows/build.yml) from this repository's source code. Never a file built on someone's own PC.
- **Committer and reviewer:** [mjebril93](https://github.com/mjebril93). Changes from anyone else are reviewed before they're merged.
- **Approver:** [mjebril93](https://github.com/mjebril93). Every release is approved by hand before it's signed.
- **Privacy:** see the [privacy policy](PRIVACY.md).
- **System changes:** PcWorkbench asks before it deletes or ends something, and changes can be undone from the app where Windows allows it.
- **Uninstalling:** Windows Settings → Apps → PcWorkbench → Uninstall.

## Setting it up (for the maintainer)

1. Turn on two-factor authentication on GitHub.
2. Apply at [signpath.org/apply](https://signpath.org/apply).
3. After approval, in SignPath: add the predefined *GitHub.com* trusted build system and link it to the project, install the SignPath GitHub App on this repository, and use [artifact-configuration.xml](../.signpath/artifact-configuration.xml) as the artifact configuration.
4. On GitHub, under Settings → Secrets and variables → Actions, add the secret `SIGNPATH_API_TOKEN` and the variables `SIGNPATH_ORGANIZATION_ID`, `SIGNPATH_PROJECT_SLUG` and `SIGNPATH_POLICY_SLUG`.
5. Change the status at the top of this page.

## Making a release

1. Set the version in `src/PcWorkbench.App/PcWorkbench.App.csproj`, commit and push.
2. Push a tag with the same number, such as `v1.4.0`. GitHub tests and builds the app.
3. Approve the signing request on signpath.io within 40 minutes (once signing is set up).
4. A draft release appears on GitHub with the finished exe. Write the notes and publish it.
