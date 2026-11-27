const hostName = "com.fylr.downloads";
const stagingFolder = "_Fylr Downloads";
const recordPrefix = "download:";
const connectionErrorKey = "connectionError";

const operations = new Map();
const picking = new Set();
const moving = new Set();
let pickerQueue = Promise.resolve();
let pendingPing;

function recordKey(id) {
    return recordPrefix + id;
}

async function getRecord(id) {
    const key = recordKey(id);
    return (await chrome.storage.local.get(key))[key];
}

function saveRecord(record) {
    return chrome.storage.local.set({
        [recordKey(record.id)]: { ...record, updated: Date.now() }
    });
}

async function getItem(id) {
    return (await chrome.downloads.search({ id }))[0];
}

function reportError(error) {
    console.error("Fylr download picker:", error);
}

function serialize(id, run) {
    const previous = operations.get(id) || Promise.resolve();
    const operation = previous.then(run, run);
    operations.set(id, operation);
    function release() {
        if (operations.get(id) === operation) operations.delete(id);
    }
    operation.then(release, release);
    return operation;
}

function schedule(id) {
    void serialize(id, () => reconcile(id)).catch(reportError);
}

function nativeRequest(request, timeout) {
    return new Promise((resolve, reject) => {
        const port = chrome.runtime.connectNative(hostName);
        let settled = false;
        let timer;

        function settle(callback, value) {
            if (settled) return;
            settled = true;
            clearTimeout(timer);
            port.disconnect();
            callback(value);
        }

        port.onMessage.addListener(response => settle(resolve, response));
        port.onDisconnect.addListener(() => {
            const detail = chrome.runtime.lastError?.message;
            settle(reject, new Error(detail || "The Fylr companion disconnected."));
        });
        if (timeout) {
            timer = setTimeout(() => {
                settle(reject, new Error("The Fylr companion did not respond."));
            }, timeout);
        }
        try {
            port.postMessage(request);
        } catch (error) {
            settle(reject, error);
        }
    });
}

async function checkConnection() {
    try {
        const response = await nativeRequest({ op: "ping" }, 3000);
        if (response?.status !== "ready") {
            throw new Error(response?.message || "The companion could not open Fylr.");
        }
        await chrome.storage.local.remove(connectionErrorKey);
        await chrome.action.setBadgeText({ text: "" });
    } catch (error) {
        await chrome.storage.local.set({ [connectionErrorKey]: error.message });
        await chrome.action.setBadgeText({ text: "!" });
        throw error;
    }
}

function ping() {
    if (!pendingPing) {
        pendingPing = checkConnection();
        function clear() {
            pendingPing = undefined;
        }
        pendingPing.then(clear, clear);
    }
    return pendingPing;
}

function windowsLeaf(filename) {
    const leaf = (filename || "").split(/[\\/]/).pop();
    let name = leaf.replace(/[<>:"/\\|?*\x00-\x1f]/g, "_").replace(/^[. ]+|[. ]+$/g, "");
    if (!name) return "download";
    const stem = name.split(".")[0].replace(/ +$/g, "");
    if (/^(?:CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])$/i.test(stem)) name = "_" + name;

    const limit = 160;
    if (name.length <= limit) return name;
    const lastDot = name.lastIndexOf(".");
    const hasExtension = lastDot > 0 && name.length - lastDot <= 24;
    const extension = hasExtension ? name.slice(lastDot) : "";
    const basename = (hasExtension ? name.slice(0, lastDot) : name)
        .slice(0, limit - extension.length)
        .replace(/[\uD800-\uDBFF]$|[. ]+$/g, "");
    return (basename || "download") + extension;
}

function parentDirectory(path) {
    const split = Math.max(path.lastIndexOf("\\"), path.lastIndexOf("/"));
    if (split < 0) return undefined;
    return path.slice(0, split === 2 && path[1] === ":" ? 3 : split);
}

function stagedDirectory(item, token) {
    const path = item.filename;
    if (typeof path !== "string" || !/^(?:[a-z]:[\\/]|\\\\)/i.test(path)) return undefined;
    const parts = path.replace(/\\/g, "/").split("/");
    if (parts.length < 4 || !parts.at(-1) || parts.at(-2) !== token
            || parts.at(-3).toLowerCase() !== stagingFolder.toLowerCase()) {
        return undefined;
    }
    const parent = parts.slice(0, -3).join("\\");
    return /^[a-z]:$/i.test(parent) ? parent + "\\" : parent;
}

async function stageDownload(item, suggest) {
    let record;
    try {
        await ping();
        record = await serialize(item.id, async () => {
            const existing = await getRecord(item.id);
            if (existing && ["waiting", "chosen", "failed"].includes(existing.phase)) return existing;
            const token = crypto.randomUUID().replaceAll("-", "");
            const result = { id: item.id, token, filename: windowsLeaf(item.filename), phase: "waiting" };
            await saveRecord(result);
            return result;
        });
    } catch (error) {
        suggest();
        return;
    }

    suggest({
        filename: stagingFolder + "/" + record.token + "/" + record.filename,
        conflictAction: "uniquify"
    });
    schedule(item.id);
}

chrome.downloads.onDeterminingFilename.addListener((item, suggest) => {
    void stageDownload(item, suggest).catch(reportError);
    return true;
});

chrome.downloads.onChanged.addListener(delta => {
    if (delta.filename || delta.state || delta.exists || delta.error) schedule(delta.id);
});

chrome.downloads.onErased.addListener(id => {
    void serialize(id, async () => {
        const record = await getRecord(id);
        if (!record) return;
        await chrome.storage.local.remove(recordKey(id));
        await forget(record.token);
    }).catch(reportError);
});

async function forget(token) {
    try {
        await nativeRequest({ op: "forget", token }, 3000);
    } catch (error) {
        reportError(error);
    }
}

async function reconcile(id) {
    const record = await getRecord(id);
    if (!record || record.phase === "moved" || record.removed) return;
    const item = await getItem(id);
    if (!item) {
        await chrome.storage.local.remove(recordKey(id));
        await forget(record.token);
        return;
    }

    const directory = stagedDirectory(item, record.token);
    if (record.phase === "canceled" || (item.error === "USER_CANCELED" && record.retry !== "canceled")) {
        await cancelStagedDownload(record, item, directory);
        return;
    }
    if (record.phase === "failed") return;
    if (!directory) {
        if (item.state === "complete") {
            await chrome.storage.local.remove(recordKey(id));
            await forget(record.token);
        }
        return;
    }

    if (record.itemState !== item.state) {
        record.itemState = item.state;
        await saveRecord(record);
    }
    if (item.state === "interrupted") return;
    if (record.phase === "waiting") queuePicker(record, directory);
    if (record.phase === "chosen" && item.state === "complete") moveDownload(record, item.filename);
}

async function cancelStagedDownload(record, item, directory) {
    try {
        if (directory && item.state === "in_progress") {
            await chrome.downloads.cancel(record.id);
            item = await getItem(record.id);
        }
        if (item?.state === "in_progress" && stagedDirectory(item, record.token)) {
            await saveRecord({ ...record, phase: "canceled" });
            return;
        }
        if (item?.state === "complete" && item.exists !== false
                && stagedDirectory(item, record.token)) {
            await chrome.downloads.removeFile(record.id);
        }
        await saveRecord({ ...record, phase: "canceled", removed: true });
        await forget(record.token);
        await pruneHistory();
    } catch (error) {
        await saveRecord({ ...record, phase: "failed", retry: "canceled", message: error.message });
    }
}

function queuePicker(record, directory) {
    const id = record.id;
    if (picking.has(id)) return;
    picking.add(id);
    pickerQueue = pickerQueue.then(async () => {
        try {
            const current = await getRecord(id);
            if (current?.phase !== "waiting" || current.token !== record.token) return;
            const item = await getItem(id);
            if (!item || item.state === "interrupted" || !stagedDirectory(item, record.token)) return;
            const preferences = await chrome.storage.local.get("lastDestination");
            const response = await nativeRequest({
                op: "pick",
                token: record.token,
                filename: record.filename,
                initialDirectory: preferences.lastDestination || directory
            });
            await serialize(id, async () => {
                const latest = await getRecord(id);
                if (latest?.phase !== "waiting" || latest.token !== record.token) {
                    await forget(record.token);
                    return;
                }
                if (response?.status === "canceled") {
                    await saveRecord({ ...latest, phase: "canceled" });
                } else if (response?.status === "chosen" && typeof response.path === "string") {
                    await saveRecord({ ...latest, phase: "chosen", path: response.path });
                    const chosenDirectory = parentDirectory(response.path);
                    if (chosenDirectory) await chrome.storage.local.set({ lastDestination: chosenDirectory });
                } else {
                    await saveRecord({
                        ...latest,
                        phase: "failed",
                        retry: "waiting",
                        message: response?.message || "The Fylr picker returned no destination."
                    });
                    return;
                }
                await reconcile(id);
            });
        } catch (error) {
            await markFailure(record, "waiting", error);
        } finally {
            picking.delete(id);
            schedule(id);
        }
    }).catch(reportError);
}

async function markFailure(record, retry, error) {
    await serialize(record.id, async () => {
        const latest = await getRecord(record.id);
        if (latest?.phase !== retry || latest.token !== record.token) return;
        await saveRecord({ ...latest, phase: "failed", retry, message: error.message });
    });
}

function moveDownload(record, source) {
    const id = record.id;
    if (moving.has(id)) return;
    moving.add(id);
    void (async () => {
        try {
            const response = await nativeRequest({ op: "finish", token: record.token, source });
            if (response?.status !== "moved" || typeof response.path !== "string") {
                throw new Error(response?.message || "The Fylr companion did not move the download.");
            }
            await serialize(id, async () => {
                const latest = await getRecord(id);
                if (latest?.token !== record.token) return;
                await saveRecord({ ...latest, phase: "moved", path: response.path });
                await forget(record.token);
                await pruneHistory();
            });
        } catch (error) {
            await markFailure(record, "chosen", error);
        } finally {
            moving.delete(id);
        }
    })().catch(reportError);
}

function recentRecords(data) {
    return Object.entries(data)
        .filter(([key]) => key.startsWith(recordPrefix))
        .map(([, record]) => record)
        .sort((a, b) => b.updated - a.updated);
}

async function pruneHistory() {
    const expired = recentRecords(await chrome.storage.local.get(null))
        .filter(record => record.phase === "moved" || record.removed)
        .slice(24)
        .map(record => recordKey(record.id));
    if (expired.length) await chrome.storage.local.remove(expired);
}

async function resumePending() {
    for (const record of recentRecords(await chrome.storage.local.get(null))) schedule(record.id);
}

chrome.runtime.onStartup.addListener(() => { void resumePending().catch(reportError); });
chrome.runtime.onInstalled.addListener(() => { void resumePending().catch(reportError); });
void resumePending().catch(reportError);

chrome.runtime.onMessage.addListener((request, sender, respond) => {
    if (sender.id !== chrome.runtime.id) return;
    void handlePopup(request).then(respond, error => respond({ error: error.message }));
    return true;
});

async function handlePopup(request) {
    if (request?.command === "status") {
        const data = await chrome.storage.local.get(null);
        return { downloads: recentRecords(data), connectionError: data[connectionErrorKey] };
    }
    if (request?.command === "test") {
        await ping();
        return { ready: true };
    }
    if (!Number.isInteger(request?.id) || request.id < 0) {
        throw new Error("The selected download is unavailable.");
    }
    if (request.command === "retry") {
        await serialize(request.id, async () => {
            const record = await getRecord(request.id);
            if (record?.phase !== "failed") return;
            const { retry, message, ...rest } = record;
            await saveRecord({ ...rest, phase: retry });
            await reconcile(request.id);
        });
        return { ready: true };
    }
    if (request.command === "show") {
        const record = await getRecord(request.id);
        const item = record && await getItem(record.id);
        if (!item || !stagedDirectory(item, record.token) || item.exists === false) {
            throw new Error("There is no staged file to show.");
        }
        chrome.downloads.show(request.id);
        return { ready: true };
    }
    throw new Error("Unknown Fylr download action.");
}
