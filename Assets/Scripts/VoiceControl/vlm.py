import base64
import io
from flask import Flask, request, jsonify
from PIL import Image
import ollama
import whisper
import os

app = Flask(__name__)
stt_model = whisper.load_model("base.en")

default_text = """
    You are a Unity Scene Assistant.
    Using the image and the voice command, respond ONLY with a JSON that fits one of the following commands.
    Again, the only response should be the final JSON!

    If the command is to add an object, output:
    {
        "command": "add_object",
        "name": "",
        "primitive": "",
        "position": []
    }

    If the command is to delete an object, output:
    {
        "command": "delete_object",
        "name": ""
    }

    If the command is to rotate an object, output:
    {
        "command": "rotate_object",
        "name": "",
        "rotation": []
    }

    If the command is to translate an object, output:
    {
        "command": "translate_object",
        "name": "",
        "translation": []
    }
    """

@app.route("/process", methods=["POST"])
def process_input():
    data = request.get_json()

    image_b64 = data.get("image")
    audio_b64 = data.get("audio")

    temp_audio_file = "temp.wav"
    try:
        audio_bytes = base64.b64decode(audio_b64)

        with open(temp_audio_file, "wb") as f:
            f.write(audio_bytes)

        print("Transcribing audio...")
        result = stt_model.transcribe(temp_audio_file)
        voice_command_text = result["text"]
        print(f"Transcribed text: {voice_command_text}")

    finally:
        if os.path.exists(temp_audio_file):
            os.remove(temp_audio_file)

    full_prompt = f"{default_text}\n\n{voice_command_text}"

    response = ollama.chat(
        model="llama3.2-vision",
        messages=[
            {
                "role": "user",
                "content": full_prompt,  
                "images": [image_b64]
            }
        ],
    )

    result = response['message']['content']

    return jsonify({"result": result})

if __name__ == "__main__":
    app.run(host="0.0.0.0", port=5000)
