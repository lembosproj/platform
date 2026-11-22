// What the server cannot know about the client. Read once, on the first render of a circuit.
window.getBrowserInfo = function () {
    const options = Intl.DateTimeFormat().resolvedOptions();

    return {
        timeZone: options.timeZone,
        userAgent: navigator.userAgent
    };
};
