/**
 * Regression tests for Dependabot pull request title generation.
 *
 * Tests follow Arrange-Act-Assert structure. GitHub API behavior is verified
 * through an injected fetch implementation, so the suite never mutates a
 * real pull request.
 */
import assert from 'node:assert/strict';
import test from 'node:test';

import {
    extractPackageNames,
    createTitle,
    updatePullRequestTitle
} from './dependabot-pr-title.mjs';

/**
 * Representative Dependabot body from PR #472.
 * Verifies extraction of a single NuGet dependency.
 */
const pr472Body = `
Updated [Microsoft.Web.WebView2](https://aka.ms/webview) from 1.0.4370.26 to 1.0.4402.50.
`;

/**
 * Representative grouped NuGet update body from PR #463.
 * Includes release-note sections that must not be treated as updated packages.
 */
const pr463Body = `
Updated [Microsoft.Extensions.Hosting](https://github.com/dotnet/dotnet) from 11.0.0 to 11.0.1.

<details>
<summary>Release notes</summary>
Bump github/codeql-action/init from 4.38.0 to 4.39.5
</details>

Updated [System.Security.Cryptography.ProtectedData](https://github.com/dotnet/dotnet) from 11.0.0 to 11.0.1.

<details>
<summary>Release notes</summary>
No release notes found.
</details>

Updated [YamlDotNet](https://github.com/aaubry/YamlDotNet) from 18.1.0 to 18.1.1.
`;

/**
 * Representative grouped Serilog update body from PR #429.
 * Verifies extraction of multiple packages from one grouped PR.
 */
const pr429Body = `
Updated [Serilog](https://github.com/serilog/serilog) from 4.4.0 to 4.4.2.

<details>
<summary>Release notes</summary>
Release notes mentioning unrelated dependencies.
</details>

Updated [Serilog.Extensions.Hosting](https://github.com/serilog/serilog) from 11.0.0 to 11.0.1.

Updated [Serilog.Extensions.Logging](https://github.com/serilog/serilog) from 11.0.0 to 11.0.1.
`;

/**
 * Verifies extraction and title generation for a single linked NuGet package.
 * Arrange: use the representative PR #472 description.
 * Act: extract package names and generate the title.
 * Assert: the title identifies Microsoft.Web.WebView2 only.
 */
test('PR #472: identifies the actual updated package', () => {
    const names = extractPackageNames(pr472Body);

    assert.deepEqual(names, ['Microsoft.Web.WebView2']);
    assert.equal(createTitle(names), 'Bump Microsoft.Web.WebView2');
});

/**
 * Verifies grouped NuGet package extraction while ignoring release-note content.
 * Arrange: use the representative PR #463 description.
 * Act: extract package names and generate the title.
 * Assert: all three actual package names are retained in their original order.
 */
test('PR #463: identifies all three updated packages', () => {
    const names = extractPackageNames(pr463Body);

    assert.deepEqual(names, [
        'Microsoft.Extensions.Hosting',
        'System.Security.Cryptography.ProtectedData',
        'YamlDotNet'
    ]);

    assert.equal(
        createTitle(names),
        'Bump Microsoft.Extensions.Hosting, System.Security.Cryptography.ProtectedData and YamlDotNet'
    );
});

/**
 * Verifies extraction of all packages from the grouped Serilog update.
 * Arrange: use the representative PR #429 description.
 * Act: extract package names and generate the title.
 * Assert: all three Serilog package names appear in the generated title.
 */
test('PR #429: identifies the three Serilog packages', () => {
    const names = extractPackageNames(pr429Body);

    assert.deepEqual(names, [
        'Serilog',
        'Serilog.Extensions.Hosting',
        'Serilog.Extensions.Logging'
    ]);

    assert.equal(
        createTitle(names),
        'Bump Serilog, Serilog.Extensions.Hosting and Serilog.Extensions.Logging'
    );
});

/**
 * Verifies support for plain-text and inline-code package-name formats.
 * Arrange: provide one plain-text and one inline-code dependency entry.
 * Act: extract package names.
 * Assert: both package names are returned in description order.
 */
test('plain and code-formatted package names remain supported', () => {
    const body = `
Bumps Contoso.Package from 1.0.0 to 2.0.0.
Bumps \`Fabrikam.Package\` from 1.0.0 to 2.0.0.
`;

    assert.deepEqual(extractPackageNames(body), [
        'Contoso.Package',
        'Fabrikam.Package'
    ]);
});

/**
 * Verifies extraction of multiple linked GitHub Actions dependencies.
 * Arrange: provide a grouped update description containing two actions.
 * Act: extract package names and generate the title.
 * Assert: both action identifiers are included without their Markdown URLs.
 */
test('GitHub Actions grouped updates identify each action', () => {
    const body = `
Bumps [actions/checkout](https://github.com/actions/checkout) from 4.2.2 to 5.0.0.
Bumps [github/codeql-action](https://github.com/github/codeql-action) from 3.28.17 to 4.0.0.
`;

    const names = extractPackageNames(body);

    assert.deepEqual(names, [
        'actions/checkout',
        'github/codeql-action'
    ]);

    assert.equal(
        createTitle(names),
        'Bump actions/checkout and github/codeql-action'
    );
});

/**
 * Verifies that dependency mentions inside HTML details sections are ignored.
 * Arrange: include an unrelated package inside release notes and a real update outside.
 * Act: extract package names.
 * Assert: only the package updated outside the details section is returned.
 */
test('release-note content is excluded from package extraction', () => {
    const body = `
<details>
<summary>Release notes</summary>
Updated [Unrelated.Package](https://example.com) from 1.0.0 to 2.0.0.
</details>

Updated [Actual.Package](https://example.com) from 1.0.0 to 2.0.0.
`;

    assert.deepEqual(extractPackageNames(body), ['Actual.Package']);
});

/**
 * Verifies case-insensitive de-duplication while preserving first occurrence.
 * Arrange: provide differently-cased occurrences of the same package.
 * Act: extract package names.
 * Assert: one entry remains with its original spelling and position.
 */
test('duplicate package names are removed without changing order', () => {
    const body = `
Updated [YamlDotNet](https://example.com) from 18.1.0 to 18.1.1.
Updated [yamldotnet](https://example.com) from 18.1.1 to 18.1.2.
`;

    assert.deepEqual(extractPackageNames(body), ['YamlDotNet']);
});

/**
 * Verifies safe behavior when a description contains no recognizable packages.
 * Arrange: provide a description without dependency update entries.
 * Act: extract package names and generate a title.
 * Assert: extraction returns an empty array and title generation returns null.
 */
test('empty package lists do not generate misleading titles', () => {
    assert.deepEqual(extractPackageNames('No dependency updates.'), []);
    assert.equal(createTitle([]), null);
});

/**
 * Verifies that long dependency names cannot produce an oversized PR title.
 * Arrange: provide package names whose combined title exceeds the limit.
 * Act: generate the title.
 * Assert: the returned title does not exceed 256 characters.
 */
test('generated titles respect GitHub title length limits', () => {
    const title = createTitle([
        'A'.repeat(300),
        'Second.Package'
    ]);

    assert.ok(title.length <= 256);
});

/**
 * Verifies the GitHub update request changes only the title property.
 * Arrange: inject a mock fetch implementation to capture the outgoing request.
 * Act: invoke the title-update operation.
 * Assert: the request uses PATCH and its JSON body contains only title.
 */
test('GitHub API PATCH modifies only the title property', async () => {
    let capturedUrl;
    let capturedOptions;

    await updatePullRequestTitle({
        repository: 'example/desk-vault',
        pullRequestNumber: 1,
        title: 'Bump Microsoft.Web.WebView2',
        token: 'test-token',

        fetchImpl: async (url, options) => {
            capturedUrl = url;
            capturedOptions = options;

            return {
                ok: true,
                status: 200,
                text: async () => ''
            };
        }
    });

    assert.equal(
        capturedUrl,
        'https://api.github.com/repos/example/desk-vault/pulls/1'
    );

    assert.equal(capturedOptions.method, 'PATCH');

    const payload = JSON.parse(capturedOptions.body);

    assert.deepEqual(payload, {
        title: 'Bump Microsoft.Web.WebView2'
    });

    assert.deepEqual(Object.keys(payload), ['title']);
});
