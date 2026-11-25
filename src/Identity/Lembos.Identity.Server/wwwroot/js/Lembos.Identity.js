const browserSupportsPasskeys =
  typeof navigator.credentials !== 'undefined' &&
  typeof window.PublicKeyCredential !== 'undefined' &&
  typeof window.PublicKeyCredential.parseCreationOptionsFromJSON === 'function' &&
  typeof window.PublicKeyCredential.parseRequestOptionsFromJSON === 'function';

async function fetchWithErrorHandling(url, options = {}) {
  const response = await fetch(url, {
    credentials: 'include',
    ...options
  });
  if (!response.ok) {
    console.error(`The server responded with status ${response.status}.`);
    throw new Error(await response.text());
  }
  return response;
}

async function createCredential(headers, signal) {
  const optionsResponse = await fetchWithErrorHandling('/account/passkey-creation-options', {
    method: 'POST',
    headers,
    signal,
  });
  const optionsJson = await optionsResponse.json();
  const options = PublicKeyCredential.parseCreationOptionsFromJSON(optionsJson);
  return await navigator.credentials.create({publicKey: options, signal});
}

async function requestCredential(email, mediation, headers, signal) {
  const optionsResponse = await fetchWithErrorHandling(`/account/passkey-request-options?username=${email}`, {
    method: 'POST',
    headers,
    signal,
  });
  const optionsJson = await optionsResponse.json();
  const options = PublicKeyCredential.parseRequestOptionsFromJSON(optionsJson);
  return await navigator.credentials.get({publicKey: options, mediation, signal});
}

async function obtainCredential(requestTokenName, requestTokenValue, operation, email, useConditionalMediation, signal) {
  if (!browserSupportsPasskeys) {
    throw new Error('ErrorPasskeyFeaturesMissing');
  }

  const headers = {
    [requestTokenName]: requestTokenValue,
  };

  if (operation === 'Create') {
    return await createCredential(headers, signal);
  } else if (operation === 'Request') {
    const mediation = useConditionalMediation ? 'conditional' : undefined;
    return await requestCredential(email, mediation, headers, signal);
  } else {
    throw new Error(`Unknown passkey operation '${operation}'.`);
  }
}

customElements.define('passkey-submit', class extends HTMLElement {
  static formAssociated = true;

  connectedCallback() {
    this.internals = this.attachInternals();
    this.attrs = {
      operation: this.getAttribute('operation'),
      name: this.getAttribute('name'),
      emailName: this.getAttribute('email-name'),
      requestTokenName: this.getAttribute('request-token-name'),
      requestTokenValue: this.getAttribute('request-token-value'),
    };

    this.internals.form.addEventListener('submit', (event) => {
      if (event.submitter?.name === '__passkeySubmit') {
        event.preventDefault();
        this.obtainAndSubmitCredential();
      }
    });

    this.tryAutofillPasskey();
  }

  disconnectedCallback() {
    this.abortController?.abort();
  }

  async obtainAndSubmitCredential(useConditionalMediation = false) {
    this.abortController?.abort();
    this.abortController = new AbortController();
    const signal = this.abortController.signal;
    const formData = new FormData();
    try {
      
      const email = new FormData(this.internals.form).get(this.attrs.emailName);
      const credential = await obtainCredential(
        this.attrs.requestTokenName,
        this.attrs.requestTokenValue,
        this.attrs.operation,
        email,
        useConditionalMediation, 
        signal);
      const credentialJson = JSON.stringify(credential);
      formData.append(`${this.attrs.name}.CredentialJson`, credentialJson);
    } catch (error) {
      if (error.name === 'AbortError') {
        // The user explicitly canceled the operation - return without error.
        return;
      }
      console.error(error);
      if (useConditionalMediation) {
        // An error occurred during conditional mediation, which is not user-initiated.
        // We log the error in the console but do not relay it to the user.
        return;
      }
      const errorMessage = error.name === 'NotAllowedError'
        ? 'ErrorPasskeyMissing'
        : error.message;
      formData.append(`${this.attrs.name}.Error`, errorMessage);
    }
    this.internals.setFormValue(formData);
    this.internals.form.submit();
  }

  async tryAutofillPasskey() {
    if (browserSupportsPasskeys && this.attrs.operation === 'Request' && await PublicKeyCredential.isConditionalMediationAvailable?.()) {
      await this.obtainAndSubmitCredential(/* useConditionalMediation */ true);
    }
  }
});

// Copy buttons (CopyableCode): any [data-copy] copies its value. Listened for on the document rather than wired
// per button, so it works on a statically rendered page and inside a live circuit alike, for buttons Blazor adds
// after this script ran. The tick is shown only once the browser has accepted the text.
document.addEventListener('click', async (event) => {
  const button = event.target.closest('[data-copy]');
  if (!button) {
    return;
  }

  if (await copy(button.dataset.copy)) {
    button.classList.add('copied');
    setTimeout(() => button.classList.remove('copied'), 1500);
    return;
  }

  // Nothing reached the clipboard, so the text is selected instead: the person sees what to copy and copies it
  // with the keyboard, rather than pressing a button that seems to do nothing.
  const text = button.closest('.copyable-code')?.querySelector('.copyable-code-text');
  if (text) {
    window.getSelection().selectAllChildren(text);
  }
});

// The Clipboard API first. Where a browser lacks it or refuses it (some Safari versions, a page without HTTPS, a
// denied permission), the older copy command still works while the click is being handled.
async function copy(value) {
  if (navigator.clipboard?.writeText) {
    try {
      await navigator.clipboard.writeText(value);
      return true;
    } catch (error) {
      console.warn('The clipboard refused the text; trying the copy command.', error);
    }
  }

  const area = document.createElement('textarea');
  area.value = value;
  area.setAttribute('readonly', '');
  area.style.position = 'fixed';
  area.style.opacity = '0';
  document.body.append(area);
  area.select();

  try {
    return document.execCommand('copy');
  } catch {
    return false;
  } finally {
    area.remove();
  }
}
