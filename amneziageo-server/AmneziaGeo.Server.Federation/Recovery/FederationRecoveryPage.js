"use strict";

const words = {
  en: {
    heading: "Restore configuration",
    "challenge-label": "Device challenge",
    "copy-challenge": "Copy",
    instructions: "Send this challenge to the trusted server's administrator. Keep this page open while they approve the request.",
    "code-label": "One-time recovery code",
    redeem: "Restore",
    restoring: "Restoring…",
    "link-label": "VPN configuration link",
    "import-instructions": "Copy this link and import it into your VPN app. It contains the private key.",
    clear: "Clear",
    "copy-link": "Copy link",
    copied: "Copied.",
    select: "Selected. Copy the text manually.",
    unavailable: "This browser could not create a request. Open this page in a browser with HTTPS and Web Crypto support.",
    invalidCode: "Enter the one-time recovery code.",
    denied: "The code is invalid, expired or belongs to a different device.",
    unavailableServer: "The trusted server could not complete the request. Try again.",
    limit: "Too many attempts. Try again later.",
    cleared: "The configuration link has been cleared.",
  },
  ru: {
    heading: "Восстановление конфигурации",
    "challenge-label": "Запрос устройства",
    "copy-challenge": "Копировать",
    instructions: "Передайте запрос администратору доверенного сервера. Оставьте страницу открытой, пока он подтверждает запрос.",
    "code-label": "Одноразовый код восстановления",
    redeem: "Восстановить",
    restoring: "Восстановление…",
    "link-label": "Ссылка на конфигурацию VPN",
    "import-instructions": "Скопируйте ссылку и импортируйте её в VPN-приложение. Она содержит приватный ключ.",
    clear: "Очистить",
    "copy-link": "Копировать ссылку",
    copied: "Скопировано.",
    select: "Текст выделен. Скопируйте его вручную.",
    unavailable: "Браузер не смог создать запрос. Откройте страницу в браузере с поддержкой HTTPS и Web Crypto.",
    invalidCode: "Введите одноразовый код восстановления.",
    denied: "Код неверный, просрочен или выдан для другого устройства.",
    unavailableServer: "Доверенный сервер не смог выполнить запрос. Попробуйте ещё раз.",
    limit: "Слишком много попыток. Попробуйте позже.",
    cleared: "Ссылка на конфигурацию очищена.",
  },
};

const language = navigator.language.toLowerCase().startsWith("ru") ? "ru" : "en";
const strings = words[language];
const at = (id) => document.getElementById(id);
const request = at("request");
const result = at("result");
const challenge = at("challenge");
const code = at("code");
const link = at("link");
const redeem = at("redeem");
const copyChallenge = at("copy-challenge");
const status = at("status");
const token = /^[A-Za-z0-9_-]{43}$/;
const endpoint = new URL(location.href);
endpoint.pathname = endpoint.pathname.replace(/\/+$/, "") + "/redeem";
endpoint.search = "";
endpoint.hash = "";

let deviceSecret = "";
let pending = null;
let expires = 0;
let epoch = 0;

document.documentElement.lang = language;
document.title = strings.heading + " | AmneziaGeo";
for (const [id, text] of Object.entries(strings)) {
  const element = at(id);
  if (element) {
    element.textContent = text;
  }
}

const base64url = (bytes) => btoa(String.fromCharCode(...bytes)).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");

function announce(text, error = false) {
  status.textContent = text;
  status.toggleAttribute("data-error", error);
}

function clear() {
  epoch++;
  clearTimeout(expires);
  pending?.abort();
  pending = null;
  deviceSecret = "";
  challenge.value = "";
  code.value = "";
  link.value = "";
  request.hidden = false;
  result.hidden = true;
  copyChallenge.disabled = true;
  code.disabled = true;
  redeem.disabled = true;
  redeem.textContent = strings.redeem;
  request.removeAttribute("aria-busy");
}

async function start() {
  clear();
  const generation = epoch;
  try {
    const bytes = crypto.getRandomValues(new Uint8Array(32));
    const secret = base64url(bytes);
    bytes.fill(0);
    const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(secret));
    if (generation !== epoch) {
      return;
    }

    deviceSecret = secret;
    challenge.value = base64url(new Uint8Array(digest));
    copyChallenge.disabled = false;
    code.disabled = false;
    redeem.disabled = false;
  } catch {
    if (generation === epoch) {
      announce(strings.unavailable, true);
    }
  }
}

async function copy(field) {
  if (!field.value) {
    return;
  }

  try {
    await navigator.clipboard.writeText(field.value);
    announce(strings.copied);
  } catch {
    field.focus();
    field.select();
    announce(strings.select);
  }
}

copyChallenge.addEventListener("click", () => void copy(challenge));
at("copy-link").addEventListener("click", () => void copy(link));

function restart() {
  announce(strings.cleared);
  void start();
}

at("clear").addEventListener("click", restart);
request.addEventListener("submit", async (event) => {
  event.preventDefault();
  if (!deviceSecret || pending) {
    return;
  }

  const submitted = code.value.trim();
  if (!token.test(submitted)) {
    announce(strings.invalidCode, true);
    code.focus();
    return;
  }

  const controller = new AbortController();
  pending = controller;
  redeem.disabled = true;
  code.disabled = true;
  redeem.textContent = strings.restoring;
  request.setAttribute("aria-busy", "true");
  announce("");
  try {
    const response = await fetch(endpoint, {
      method: "POST",
      mode: "same-origin",
      credentials: "omit",
      cache: "no-store",
      redirect: "error",
      referrerPolicy: "no-referrer",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ code: submitted, deviceSecret }),
      signal: controller.signal,
    });

    if (controller.signal.aborted) {
      return;
    }

    if (!response.ok) {
      const problem = response.status === 429 ? strings.limit : response.status >= 500 ? strings.unavailableServer : strings.denied;
      announce(problem, true);
      return;
    }

    const recovered = await response.json();
    if (controller.signal.aborted) {
      return;
    }

    if (typeof recovered?.link !== "string" || !/^vpn:\/\/[A-Za-z0-9_-]+$/.test(recovered.link)) {
      announce(strings.unavailableServer, true);
      return;
    }

    clear();
    link.value = recovered.link;
    request.hidden = true;
    result.hidden = false;
    link.focus();
    expires = setTimeout(restart, 120000);
  } catch {
    if (!controller.signal.aborted) {
      announce(strings.unavailableServer, true);
    }
  } finally {
    if (pending === controller) {
      pending = null;
      code.disabled = false;
      redeem.disabled = false;
      redeem.textContent = strings.redeem;
      request.removeAttribute("aria-busy");
    }
  }
});

window.addEventListener("pagehide", clear);
window.addEventListener("pageshow", (event) => {
  if (event.persisted) {
    announce("");
    void start();
  }
});
void start();
