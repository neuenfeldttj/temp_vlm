using UnityEngine;
using UnityEngine.Networking;
using System.Collections;
using System.Text;
using System.IO;

public class SendToPython : MonoBehaviour
{

    public float threshold = 0.1f;
    public float silenceTimeout = 2.0f;
    public int sampleWindow = 64;

    private AudioClip micClip;
    private string micName;
    private bool isSpeaking;
    private float silenceTimer;
    
    private int startSamplePos; 

    [System.Serializable]
    public class VlmPayload
    {
        public string image;
        public string audio;
    }

    void Start()
    {
        micName = Microphone.devices[0];
        // Start a 10-second looping clip
        micClip = Microphone.Start(micName, true, 10, 16000); 
    }

    void Update()
    {
        float volume = GetAveragedVolume();
        if (volume > threshold)
        {
            if (!isSpeaking)
            {
                isSpeaking = true;
                Debug.Log("Start recording");
                
                // --- ADD THIS: Remember where we started speaking ---
                startSamplePos = Microphone.GetPosition(micName);
                
                // Start the coroutine (it will wait for silence)
                StartCoroutine(SendOnVoiceDetected());
            }
            silenceTimer = 0f;
        }
        else if (isSpeaking)
        {
            silenceTimer += Time.deltaTime;
            if (silenceTimer >= silenceTimeout)
            {
                isSpeaking = false;
                Debug.Log("Stop recording.");
                // The SendOnVoiceDetected coroutine will now continue
            }
        }
    }

    float GetAveragedVolume()
    {
        float[] data = new float[sampleWindow];
        int micPos = Microphone.GetPosition(micName) - sampleWindow + 1;
        if (micPos < 0) return 0;
        micClip.GetData(data, micPos);
        float sum = 0;
        for (int i = 0; i < sampleWindow; i++) sum += data[i] * data[i];
        return Mathf.Sqrt(sum / sampleWindow);
    }

    // This function is fine as-is
    public byte[] AudioClipToWavBytes(AudioClip clip)
    {
        float[] samples = new float[clip.samples * clip.channels];
        clip.GetData(samples, 0);

        using (MemoryStream memoryStream = new MemoryStream())
        {
            using (BinaryWriter writer = new BinaryWriter(memoryStream))
            {
                // WAV Header
                writer.Write(new char[] { 'R', 'I', 'F', 'F' });
                writer.Write(36 + samples.Length * 2); // ChunkSize
                writer.Write(new char[] { 'W', 'A', 'V', 'E' });

                // FMT chunk
                writer.Write(new char[] { 'f', 'm', 't', ' ' });
                writer.Write(16); // Subchunk1Size
                writer.Write((ushort)1); // AudioFormat (1 = PCM)
                writer.Write((ushort)clip.channels);
                writer.Write(clip.frequency); // SampleRate
                writer.Write(clip.frequency * clip.channels * 2); // ByteRate
                writer.Write((ushort)(clip.channels * 2)); // BlockAlign
                writer.Write((ushort)16); // BitsPerSample

                // DATA chunk
                writer.Write(new char[] { 'd', 'a', 't', 'a' });
                writer.Write(samples.Length * 2); // Subchunk2Size

                // Convert Float Data to 16-bit PCM
                foreach (float sample in samples)
                {
                    float clamped = Mathf.Clamp(sample, -1f, 1f);
                    short pcmSample = (short)(clamped * short.MaxValue);
                    writer.Write(pcmSample);
                }

                writer.Flush();
                return memoryStream.ToArray();
            }
        }
    }
    
    // --- THIS FUNCTION IS MODIFIED ---
    IEnumerator SendOnVoiceDetected()
    {
        // 1. Wait until the user stops talking
        while (isSpeaking) yield return null;
        
        // 2. Capture the end position
        int endSamplePos = Microphone.GetPosition(micName);

        // 3. Take the screenshot
        Texture2D screenshot = Capture(Camera.main);
        byte[] imageBytes = screenshot.EncodeToPNG();

        // 4. Calculate the number of samples in the recording
        int sampleCount = endSamplePos - startSamplePos;
        if (sampleCount < 0)
        {
            // The recording looped around the buffer
            sampleCount = (micClip.samples - startSamplePos) + endSamplePos;
        }

        if (sampleCount == 0)
        {
            Debug.LogError("No audio samples captured.");
            yield break; // Exit coroutine
        }

        // 5. Get the audio data from the clip
        float[] samples = new float[sampleCount * micClip.channels];
        if (endSamplePos > startSamplePos)
        {
            // Normal case, no loop
            micClip.GetData(samples, startSamplePos);
        }
        else
        {
            // Loop case, get data in two parts
            int part1Count = micClip.samples - startSamplePos;
            float[] part1Data = new float[part1Count * micClip.channels];
            micClip.GetData(part1Data, startSamplePos);

            int part2Count = endSamplePos;
            float[] part2Data = new float[part2Count * micClip.channels];
            micClip.GetData(part2Data, 0);

            // Combine
            System.Array.Copy(part1Data, samples, part1Data.Length);
            System.Array.Copy(part2Data, 0, samples, part1Data.Length, part2Data.Length);
        }

        // 6. Create a new, temporary clip with *only* the trimmed data
        AudioClip trimmedClip = AudioClip.Create("trimmed_speech", sampleCount, micClip.channels, micClip.frequency, false);
        trimmedClip.SetData(samples, 0);

        // 7. Convert the new TRUNCATED clip to Base64
        string imageBase64 = System.Convert.ToBase64String(imageBytes);
        string audioBase64 = System.Convert.ToBase64String(AudioClipToWavBytes(trimmedClip));

        // 8. Send to Python server
        VlmPayload payload = new VlmPayload
        {
            image = imageBase64,
            audio = audioBase64 
        };

        string json = JsonUtility.ToJson(payload);
        byte[] bodyRaw = Encoding.UTF8.GetBytes(json);

        using (UnityWebRequest req = new UnityWebRequest("http://localhost:5000/process", "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(bodyRaw);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");

            yield return req.SendWebRequest();

            if (req.result != UnityWebRequest.Result.Success)
                Debug.LogError(req.error);
            else
                Debug.Log("Response:\n\n\n" + req.downloadHandler.text);
        }
    }

    public Texture2D Capture(Camera cam, int width = 1024, int height = 1024)
    {
        // Create a temporary RenderTexture
        RenderTexture rt = new RenderTexture(width, height, 24);
        cam.targetTexture = rt;

        // Render camera view
        cam.Render();

        // Read into Texture2D
        RenderTexture.active = rt;
        Texture2D screenshot = new Texture2D(width, height, TextureFormat.RGB24, false);
        screenshot.ReadPixels(new Rect(0, 0, width, height), 0, 0);
        screenshot.Apply();

        // Cleanup
        cam.targetTexture = null;
        RenderTexture.active = null;
        UnityEngine.Object.Destroy(rt);

        return screenshot;
    }

    
}
