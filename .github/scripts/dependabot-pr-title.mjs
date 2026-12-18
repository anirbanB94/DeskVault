import { pathToFileURL } from 'node:url';

/**
 * Removes HTML details sections from a Dependabot pull request description.
 *
 * Dependabot can include release notes inside collapsible details sections.
 * Those notes may mention unrelated dependencies and must not influence the
 * package names used to construct the pull request title.
 *
 * @param {string} markdown - Original pull request description.
 * @returns {string} Description content outside HTML details sections.
 */
function removeDetailsBlocks(markdown) {
    let depth = 0;
    const visibleLines = [];

    for (const line of markdown.split(/\r?\n/)) {
        const openings = (line.match(/<details\b/gi) || []).length;
        const closings = (line.match(/<\/details>/gi) || []).length;

        if (depth === 0 && openings === 0) {
            visibleLines.push(line);
        }

        depth += openings - closings;

        if (depth < 0) {
            depth = 0;
        }
    }

    return visibleLines.join('\n');
}

/**
 * Extracts unique dependency names from a Dependabot pull request description.
 *
 * Supports linked Markdown names, inline-code names, and plain-text names.
 * Package order and the first observed spelling are preserved.
 *
 * @param {string} body - Dependabot-generated pull request description.
 * @returns {string[]} Unique package names in their original description order.
 */
export function extractPackageNames(body) {
    if (typeof body !== 'string' || body.length === 0) {
        return [];
    }

    const visibleBody = removeDetailsBlocks(body);
    const packages = new Map();

    // Cover the package-name formats used by Dependabot in grouped update descriptions.
    const patterns = [
        /\bUpdated\s+\[([^\]]+)\]/gi,
        /\bBumps?\s+\[([^\]]+)\]/gi,
        /\bBumps?\s+`([^`]+)`\s+from\b/gi,
        /\bBumps?\s+(?!\[)([^\s`]+)\s+from\b/gi
    ];

    const matches = [];

    for (const pattern of patterns) {
        for (const match of visibleBody.matchAll(pattern)) {
            const name = match[1].trim().replace(/[.,;]+$/, '');

            if (name) {
                matches.push({
                    index: match.index,
                    name
                });
            }
        }
    }

    // Preserve the order in which dependencies appear in the PR description.
    matches.sort((left, right) => left.index - right.index);

    // Keep the first spelling of each case-insensitive package name.
    for (const { name } of matches) {
        const key = name.toLowerCase();

        if (!packages.has(key)) {
            packages.set(key, name);
        }
    }

    return [...packages.values()];
}

/**
 * Builds a readable title from the extracted dependency names.
 *
 * The title includes as many package names as possible while respecting
 * GitHub's pull request title length limit.
 *
 * @param {string[]} names - Dependency names to include in the title.
 * @returns {string | null} Generated title, or null when no names are supplied.
 */
export function createTitle(names) {
    const packages = new Map();

    for (const candidate of names) {
        if (typeof candidate !== 'string') {
            continue;
        }

        const name = candidate.trim();

        if (name) {
            const key = name.toLowerCase();
            if (!packages.has(key)) {
                packages.set(key, name);
            }
        }
    }

    const uniqueNames = [...packages.values()];

    if (uniqueNames.length === 0) {
        return null;
    }

    /**
     * Formats package names as a readable comma-separated phrase.
     *
     * @param {string[]} values - Package names to format.
     * @returns {string} Human-readable package-name phrase.
     */
    function formatNames(values) {
        if (values.length === 1) return values[0];

        if (values.length === 2) {
            return `${values[0]} and ${values[1]}`;
        }

        return `${values.slice(0, -1).join(', ')} and ${values.at(-1)}`;
    }

    // Reduce the number of displayed names until the title fits GitHub's limit.
    for (let count = uniqueNames.length; count >= 1; count--) {
        const visible = uniqueNames.slice(0, count);
        const remaining = uniqueNames.length - count;

        const suffix = remaining > 0
            ? ` (+${remaining} more)`
            : '';

        const title = `Bump ${formatNames(visible)}${suffix}`;

        if (title.length <= 256) {
            return title;
        }
    }

    return `Bump ${uniqueNames.length} dependencies`;
}

/**
 * Retrieves the current pull request state from the GitHub REST API.
 *
 * This read is used to verify that the pull request still matches the
 * successful Test workflow run before any title mutation is attempted.
 *
 * @param {string} repository - Repository in owner/name format.
 * @param {number} number - Pull request number.
 * @param {string} token - GitHub Actions authentication token.
 * @returns {Promise<object>} Current GitHub pull request representation.
 * @throws {Error} When GitHub rejects the request or returns an unsuccessful status.
 */
async function getPullRequest(repository, number, token) {
    const response = await fetch(
        `https://api.github.com/repos/${repository}/pulls/${number}`,
        {
            method: 'GET',
            headers: {
                Authorization: `Bearer ${token}`,
                Accept: 'application/vnd.github+json',
                'X-GitHub-Api-Version': '2022-11-28'
            }
        }
    );

    const responseText = await response.text();

    if (!response.ok) {
        throw new Error(
            `GitHub PR read failed (${response.status}): ${responseText}`
        );
    }

    return JSON.parse(responseText);
}


/**
 * Updates exactly one property of a GitHub pull request: its title.
 *
 * The PATCH payload deliberately contains only the title property. The
 * injectable fetch implementation allows the API request to be verified
 * without making a real GitHub API mutation during tests.
 *
 * @param {object} options - GitHub request configuration.
 * @param {string} options.repository - Repository in owner/name format.
 * @param {number} options.pullRequestNumber - Target pull request number.
 * @param {string} options.title - Replacement pull request title.
 * @param {string} options.token - GitHub Actions authentication token.
 * @param {typeof fetch} [options.fetchImpl=fetch] - HTTP implementation.
 * @returns {Promise<void>} Resolves after GitHub accepts the title update.
 * @throws {Error} When arguments are invalid or GitHub rejects the update.
 */
export async function updatePullRequestTitle({
    repository,
    pullRequestNumber,
    title,
    token,
    fetchImpl = fetch
}) {
    if (!repository || !token) {
        throw new Error('Repository and GitHub token are required.');
    }

    if (!Number.isSafeInteger(pullRequestNumber) || pullRequestNumber <= 0) {
        throw new Error('Invalid pull request number.');
    }

    if (typeof title !== 'string' || !title || title.length > 256) {
        throw new Error('Invalid pull request title.');
    }

    const response = await fetchImpl(
        `https://api.github.com/repos/${repository}/pulls/${pullRequestNumber}`,
        {
            method: 'PATCH',
            headers: {
                Authorization: `Bearer ${token}`,
                Accept: 'application/vnd.github+json',
                'X-GitHub-Api-Version': '2022-11-28',
                'Content-Type': 'application/json'
            },
            // Keep the API payload limited to the title; do not mutate other PR metadata.
            body: JSON.stringify({ title })
        }
    );

    const responseText = await response.text();

    if (!response.ok) {
        throw new Error(
            `GitHub title update failed (${response.status}): ${responseText}`
        );
    }


}

/**
 * Coordinates the test-gated Dependabot title update.
 *
 * Reads the workflow event context, verifies the associated pull request
 * against the successful Test run, extracts package names, and performs
 * a title-only update when the current title differs.
 *
 * @returns {Promise<void>} Resolves when processing completes or is skipped.
 * @throws {Error} When required workflow context or a GitHub API operation fails.
 */
async function main() {
    const repository = process.env.REPOSITORY;
    const headBranch = process.env.HEAD_BRANCH;
    const runHeadSha = process.env.RUN_HEAD_SHA;
    const runEvent = process.env.RUN_EVENT;
    const runConclusion = process.env.RUN_CONCLUSION;
    const pullRequestNumber = Number(process.env.RUN_PR_NUMBER);
    const token = process.env.GH_TOKEN;

    if (
        !repository ||
        !headBranch ||
        !runHeadSha ||
        !runEvent ||
        !runConclusion ||
        !token
    ) {
        throw new Error('Required GitHub context is missing.');
    }

    // Recheck workflow-run eligibility here instead of relying solely on the YAML job condition.
    if (
        runConclusion !== 'success' ||
        runEvent !== 'pull_request' ||
        !headBranch.startsWith('dependabot/')
    ) {
        console.log('Workflow run is not eligible. Skipping.');
        return;
    }

    if (!/^[a-f0-9]{40}$/i.test(runHeadSha)) {
        throw new Error('Invalid Test workflow head SHA.');
    }

    if (!Number.isSafeInteger(pullRequestNumber) || pullRequestNumber <= 0) {
        console.log('No associated pull request. Skipping.');
        return;
    }

    const pr = await getPullRequest(
        repository,
        pullRequestNumber,
        token
    );

    // Reject stale runs and mismatched PRs before performing any title mutation.
    // The PR head SHA must still equal the SHA validated by the successful Test run.
    if (
        pr.state !== 'open' ||
        pr.user?.login !== 'dependabot[bot]' ||
        pr.base?.ref !== 'main' ||
        pr.head?.repo?.full_name !== repository ||
        pr.head?.ref !== headBranch ||
        pr.head?.sha !== runHeadSha
    ) {
        console.log('PR does not match the successful Test run. Skipping.');
        return;
    }

    const packageNames = extractPackageNames(pr.body || '');

    if (packageNames.length === 0) {
        console.log('No package names identified. Existing title preserved.');
        return;
    }

    const newTitle = createTitle(packageNames);

    if (pr.title === newTitle) {
        console.log('PR already has the correct title.');
        return;
    }

    await updatePullRequestTitle({
        repository,
        pullRequestNumber,
        title: newTitle,
        token
    });
    console.log(`Updated only the title of PR #${pullRequestNumber}.`);
}

// Execute the workflow entry point only when this module is invoked directly.
// Importing it from regression tests must not start GitHub API operations.
if (
    process.argv[1] &&
    import.meta.url === pathToFileURL(process.argv[1]).href
) {
    main().catch(error => {
        console.error(error);
        process.exitCode = 1;
    });
}
