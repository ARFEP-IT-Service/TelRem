// TelRem Controller – Verwaltungsoberfläche (ohne Framework, spricht direkt mit /api)
"use strict";

const $ = (sel, root = document) => root.querySelector(sel);
const state = { token: sessionStorage.getItem("telrem.token"), me: sessionStorage.getItem("telrem.me"), users: [], selectedUser: null };

// ---------------------------------------------------------------- API

async function api(method, path, body) {
  const res = await fetch(path, {
    method,
    headers: {
      ...(body ? { "Content-Type": "application/json" } : {}),
      ...(state.token ? { Authorization: `Bearer ${state.token}` } : {}),
    },
    body: body ? JSON.stringify(body) : undefined,
  });

  if (res.status === 401 && path !== "/api/auth/login") {
    logout();
    throw new Error("Sitzung abgelaufen – bitte neu anmelden.");
  }
  if (!res.ok) {
    const text = await res.text();
    let message = text;
    try { const json = JSON.parse(text); message = typeof json === "string" ? json : json.detail || json.title || text; } catch { /* kein JSON */ }
    if (res.status === 429) message = "Zu viele Versuche – bitte eine Minute warten.";
    throw new Error(message || `Fehler ${res.status}`);
  }
  return res.status === 204 ? null : res.json();
}

// ---------------------------------------------------------------- Anmeldung

function showView() {
  $("#login-view").hidden = !!state.token;
  $("#app-view").hidden = !state.token;
  if (state.token) {
    $("#whoami").textContent = state.me || "";
    showTab("users");
  }
}

function logout() {
  state.token = null;
  state.selectedUser = null;
  sessionStorage.removeItem("telrem.token");
  sessionStorage.removeItem("telrem.me");
  showView();
}

$("#login-form").addEventListener("submit", async (e) => {
  e.preventDefault();
  const form = e.target;
  $("#login-error").textContent = "";
  try {
    const login = await api("POST", "/api/auth/login", { username: form.username.value, password: form.password.value });
    if (!login.isAdmin) throw new Error("Dieses Konto hat keine Administratorrechte.");
    state.token = login.accessToken;
    state.me = login.displayName;
    sessionStorage.setItem("telrem.token", state.token);
    sessionStorage.setItem("telrem.me", state.me);
    form.reset();
    showView();
  } catch (err) {
    $("#login-error").textContent = err.message === "" || err.message.startsWith("Fehler 401")
      ? "Benutzername oder Passwort falsch." : err.message;
  }
});

$("#logout").addEventListener("click", logout);

// ---------------------------------------------------------------- Tabellen

function cell(text) {
  const td = document.createElement("td");
  td.textContent = text ?? "";
  return td;
}

function actionCell(...buttons) {
  const td = document.createElement("td");
  td.className = "actions";
  for (const [label, handler, cls] of buttons) {
    const b = document.createElement("button");
    b.textContent = label;
    if (cls) b.className = cls;
    b.addEventListener("click", handler);
    td.append(b);
  }
  return td;
}

function showError(err) { $("#app-error").textContent = err ? err.message : ""; }

async function loadUsers() {
  try {
    state.users = await api("GET", "/api/admin/users");
    showError(null);
  } catch (err) { showError(err); return; }

  const body = $("#users tbody");
  body.replaceChildren();
  for (const u of state.users) {
    const tr = document.createElement("tr");
    if (state.selectedUser?.id === u.id) tr.className = "selected";

    const nameCell = document.createElement("td");
    const link = document.createElement("button");
    link.className = "link";
    link.textContent = u.username;
    link.title = "SIP-Konten anzeigen";
    link.addEventListener("click", () => selectUser(u));
    nameCell.append(link);

    tr.append(nameCell, cell(u.displayName), cell(u.isAdmin ? "Administrator" : "Benutzer"), cell(u.isEnabled ? "Aktiv" : "Gesperrt"),
      actionCell(["SIP-Konten", () => selectUser(u)], ["Bearbeiten", () => editUser(u)], ["Löschen", () => deleteUser(u), "danger"]));
    body.append(tr);
  }

  if (state.selectedUser) {
    const still = state.users.find((u) => u.id === state.selectedUser.id);
    if (still) selectUser(still, false); else { state.selectedUser = null; $("#accounts-card").hidden = true; }
  }
}

async function selectUser(user, rerenderUsers = true) {
  state.selectedUser = user;
  $("#accounts-card").hidden = false;
  $("#accounts-user").textContent = user.displayName;
  if (rerenderUsers) {
    for (const tr of $("#users tbody").children) tr.classList.toggle("selected", tr.firstChild.textContent === user.username);
  }

  let accounts = [];
  try { accounts = await api("GET", `/api/admin/accounts?userId=${encodeURIComponent(user.id)}`); showError(null); }
  catch (err) { showError(err); }

  const body = $("#accounts tbody");
  body.replaceChildren();
  for (const a of accounts) {
    const tr = document.createElement("tr");
    tr.append(cell(a.label), cell(a.username), cell(a.domain), cell(a.transport.toUpperCase()),
      cell({ Disabled: "Aus", Optional: "Optional", Mandatory: "Pflicht" }[a.srtp] ?? a.srtp),
      actionCell(["Bearbeiten", () => editAccount(a)], ["Löschen", () => deleteAccount(a), "danger"]));
    body.append(tr);
  }
  $("#accounts").hidden = accounts.length === 0;
  $("#accounts-empty").hidden = accounts.length !== 0;
}

// ---------------------------------------------------------------- Dialoge

/** Öffnet einen Dialog; `save(form)` läuft beim Speichern, Fehler bleiben im Dialog sichtbar. */
function openDialog(dialog, save) {
  const form = $("form", dialog);
  const error = $(".error", dialog);
  error.textContent = "";
  $("button[value=cancel]", dialog).onclick = () => dialog.close();
  form.onsubmit = async (e) => {
    e.preventDefault();
    error.textContent = "";
    try { await save(form); dialog.close(); }
    catch (err) { error.textContent = err.message; }
  };
  dialog.showModal();
}

function editUser(user) {
  const dialog = $("#user-dialog");
  const form = $("#user-form");
  form.reset();
  $("#user-dialog-title").textContent = user ? `Benutzer ${user.username}` : "Neuer Benutzer";
  $("#user-password-label").textContent = user ? "Neues Passwort (leer = unverändert)" : "Passwort (mind. 8 Zeichen)";
  form.username.value = user?.username ?? "";
  form.username.disabled = !!user;
  form.displayName.value = user?.displayName ?? "";
  form.email.value = user?.email ?? "";
  form.password.required = !user;
  form.isAdmin.checked = user?.isAdmin ?? false;
  form.isEnabled.checked = user?.isEnabled ?? true;
  form.isEnabled.closest("label").hidden = !user;

  openDialog(dialog, async () => {
    const common = { displayName: form.displayName.value.trim(), email: form.email.value.trim() || null, isAdmin: form.isAdmin.checked };
    if (user) {
      await api("PUT", `/api/admin/users/${user.id}`, { ...common, email: common.email ?? "", password: form.password.value || null, isEnabled: form.isEnabled.checked });
    } else {
      await api("POST", "/api/admin/users", { ...common, username: form.username.value.trim(), password: form.password.value });
    }
    await loadUsers();
  });
}

async function deleteUser(user) {
  if (!confirm(`Benutzer „${user.username}“ mit allen SIP-Konten löschen?`)) return;
  try { await api("DELETE", `/api/admin/users/${user.id}`); await loadUsers(); }
  catch (err) { showError(err); }
}

function editAccount(account) {
  const dialog = $("#account-dialog");
  const form = $("#account-form");
  const user = state.selectedUser;
  form.reset();
  $("#account-dialog-title").textContent = account ? `SIP-Konto ${account.label}` : `Neues SIP-Konto für ${user.displayName}`;
  $("#account-password-label").textContent = account ? "Neues SIP-Passwort (leer = unverändert)" : "SIP-Passwort";
  form.label.value = account?.label ?? "";
  form.displayName.value = account?.displayName ?? user.displayName;
  form.username.value = account?.username ?? "";
  form.authUsername.value = account && account.authUsername !== account.username ? account.authUsername : "";
  form.domain.value = account?.domain ?? "";
  form.proxy.value = account?.proxy ?? "";
  form.transport.value = account?.transport ?? "Udp";
  form.srtp.value = account?.srtp ?? "Optional";

  openDialog(dialog, async () => {
    const body = {
      userId: user.id,
      label: form.label.value.trim(),
      displayName: form.displayName.value.trim(),
      username: form.username.value.trim(),
      authUsername: form.authUsername.value.trim() || null,
      password: account && !form.password.value ? null : form.password.value,
      domain: form.domain.value.trim(),
      proxy: form.proxy.value.trim() || null,
      transport: form.transport.value,
      srtp: form.srtp.value,
    };
    if (account) await api("PUT", `/api/admin/accounts/${account.id}`, body);
    else await api("POST", "/api/admin/accounts", body);
    await selectUser(user);
  });
}

async function deleteAccount(account) {
  if (!confirm(`SIP-Konto „${account.label}“ löschen?`)) return;
  try { await api("DELETE", `/api/admin/accounts/${account.id}`); await selectUser(state.selectedUser); }
  catch (err) { showError(err); }
}

// ---------------------------------------------------------------- Bereiche (Tabs)

const loaders = { users: loadUsers, contacts: loadContacts, settings: loadSettings };

function showTab(name) {
  for (const tab of document.querySelectorAll(".tabs [role=tab]")) tab.setAttribute("aria-selected", tab.dataset.tab === name);
  for (const key of Object.keys(loaders)) $(`#tab-${key}`).hidden = key !== name;
  showError(null);
  loaders[name]();
}

for (const tab of document.querySelectorAll(".tabs [role=tab]")) tab.addEventListener("click", () => showTab(tab.dataset.tab));

// ---------------------------------------------------------------- Telefonbuch

async function loadContacts() {
  let contacts = [];
  try { contacts = await api("GET", "/api/admin/contacts"); showError(null); }
  catch (err) { showError(err); }

  const body = $("#contacts tbody");
  body.replaceChildren();
  for (const c of contacts) {
    const tr = document.createElement("tr");
    tr.append(cell(c.name), cell(c.number),
      actionCell(["Bearbeiten", () => editContact(c)], ["Löschen", () => deleteContact(c), "danger"]));
    body.append(tr);
  }
  $("#contacts").hidden = contacts.length === 0;
  $("#contacts-empty").hidden = contacts.length !== 0;
}

function editContact(contact) {
  const form = $("#contact-form");
  form.reset();
  $("#contact-dialog-title").textContent = contact ? "Kontakt bearbeiten" : "Neuer Kontakt";
  form.elements.name.value = contact?.name ?? "";
  form.number.value = contact?.number ?? "";
  openDialog($("#contact-dialog"), async () => {
    const body = { name: form.elements.name.value.trim(), number: form.number.value.trim() };
    if (contact) await api("PUT", `/api/admin/contacts/${contact.id}`, body);
    else await api("POST", "/api/admin/contacts", body);
    await loadContacts();
  });
}

async function deleteContact(contact) {
  if (!confirm(`Kontakt „${contact.name}“ löschen?`)) return;
  try { await api("DELETE", `/api/admin/contacts/${contact.id}`); await loadContacts(); }
  catch (err) { showError(err); }
}

$("#new-contact").addEventListener("click", () => editContact(null));

// ---------------------------------------------------------------- Einstellungen

function addIceRow(server) {
  const row = $("#ice-row").content.firstElementChild.cloneNode(true);
  row.querySelector("[name=url]").value = server?.url ?? "";
  row.querySelector("[name=username]").value = server?.username ?? "";
  row.querySelector("[name=credential]").value = server?.credential ?? "";
  row.querySelector("button").addEventListener("click", () => row.remove());
  $("#ice-servers").append(row);
  return row;
}

async function loadSettings() {
  const form = $("#settings-form");
  $("#settings-error").textContent = "";
  $("#settings-saved").textContent = "";
  try {
    const s = await api("GET", "/api/admin/settings");
    form.codecs.value = s.codecs.join(", ");
    $("#ice-servers").replaceChildren();
    for (const server of s.iceServers) addIceRow(server);
    form.forceRelay.checked = s.forceRelay;
    form.allowLocalAccounts.checked = s.allowLocalAccounts;
    form.includeUsersInDirectory.checked = s.includeUsersInDirectory;
    // Felder, die es in der Oberfläche (noch) nicht gibt, beim Speichern unverändert zurückgeben
    form.dataset.rest = JSON.stringify({ allowSettingsChange: s.allowSettingsChange, allowCallRecording: s.allowCallRecording });
  } catch (err) { $("#settings-error").textContent = err.message; }
}

$("#add-ice").addEventListener("click", () => addIceRow(null).querySelector("input").focus());

$("#settings-form").addEventListener("submit", async (e) => {
  e.preventDefault();
  const form = e.target;
  $("#settings-error").textContent = "";
  $("#settings-saved").textContent = "";
  const body = {
    ...JSON.parse(form.dataset.rest || "{}"),
    codecs: form.codecs.value.split(",").map((c) => c.trim()).filter(Boolean),
    iceServers: [...document.querySelectorAll("#ice-servers .ice-row")].map((row) => ({
      url: row.querySelector("[name=url]").value.trim(),
      username: row.querySelector("[name=username]").value.trim() || null,
      credential: row.querySelector("[name=credential]").value || null,
    })),
    forceRelay: form.forceRelay.checked,
    allowLocalAccounts: form.allowLocalAccounts.checked,
    includeUsersInDirectory: form.includeUsersInDirectory.checked,
  };
  try {
    await api("PUT", "/api/admin/settings", body);
    await loadSettings();
    $("#settings-saved").textContent = "Gespeichert.";
  } catch (err) { $("#settings-error").textContent = err.message; }
});

$("#new-user").addEventListener("click", () => editUser(null));
$("#new-account").addEventListener("click", () => editAccount(null));

showView();
