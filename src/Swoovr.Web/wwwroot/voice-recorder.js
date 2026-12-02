// D525 (Q208, issue 449): records a voice introduction in the browser with MediaRecorder. Nothing leaves the page until the
// member chooses to save it; recording stops by itself at the limit, and the microphone is released when it stops.
window.swoovrVoice = (() => {
  let recorder = null, stream = null, chunks = [], timer = null, stopped = null;
  const kinds = ['audio/webm;codecs=opus', 'audio/ogg;codecs=opus', 'audio/mp4', 'audio/webm'];
  const kind = () => kinds.find(k => MediaRecorder.isTypeSupported(k)) || '';
  const release = () => { if (stream) stream.getTracks().forEach(t => t.stop()); stream = null; clearTimeout(timer); };
  return {
    supported: () => !!(navigator.mediaDevices && navigator.mediaDevices.getUserMedia && window.MediaRecorder),
    start: async (maxSeconds) => {
      if (recorder) return 'busy';
      try { stream = await navigator.mediaDevices.getUserMedia({ audio: true }); } catch { return 'denied'; }
      chunks = [];
      const type = kind();
      recorder = new MediaRecorder(stream, type ? { mimeType: type } : undefined);
      recorder.ondataavailable = e => { if (e.data && e.data.size) chunks.push(e.data); };
      stopped = new Promise(resolve => { recorder.onstop = () => { release(); resolve(); }; });
      recorder.start();
      timer = setTimeout(() => { if (recorder && recorder.state === 'recording') recorder.stop(); }, maxSeconds * 1000);
      return 'recording';
    },
    stop: async () => {
      if (!recorder) return null;
      if (recorder.state === 'recording') recorder.stop();
      await stopped;
      const blob = new Blob(chunks, { type: recorder.mimeType || 'audio/webm' });
      recorder = null; chunks = [];
      const bytes = new Uint8Array(await blob.arrayBuffer());
      let binary = '';
      for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
      return { contentType: blob.type.split(';')[0], base64: btoa(binary) };
    },
    cancel: () => { if (recorder && recorder.state === 'recording') { recorder.onstop = () => release(); recorder.stop(); } recorder = null; chunks = []; release(); },
  };
})();
