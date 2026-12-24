# Translates Parakeet's encoder for the Hexagon NPU of Snapdragon X computers.
# This takes many gigabytes of memory, more than most of these computers have, so
# it is done once, on GitHub's, and kritzel downloads the result.
#
#   python translate.py <encoder.onnx> <folder for the result>
import os
import sys
import time

import onnx
import onnxruntime as ort
import onnxruntime_qnn as qnn

source, target = os.path.abspath(sys.argv[1]), os.path.abspath(sys.argv[2])
os.makedirs(target, exist_ok=True)

os.add_dll_directory(os.path.dirname(qnn.get_library_path()))
ort.register_execution_provider_library('QNNExecutionProvider', qnn.get_library_path())
# The computer that translates has no such NPU; the library offers its processor in place of one.
devices = [device for device in ort.get_ep_devices() if device.ep_name == 'QNNExecutionProvider']

options = ort.SessionOptions()
options.add_session_config_entry('ep.context_enable', '1')
options.add_session_config_entry('ep.context_embed_mode', '0')
options.add_session_config_entry('ep.context_file_path', os.path.join(target, 'encoder.onnx'))
options.add_provider_for_devices(devices[:1], {
    'backend_type': 'htp',
    # Hexagon v73 with 8 MB of fast memory: the NPU in every Snapdragon X, X Plus and X Elite.
    'soc_model': '60', 'htp_arch': '73', 'vtcm_mb': '8',
    'htp_graph_finalization_optimization_mode': '3',
    'enable_htp_fp16_precision': '1',
})
started = time.time()
ort.InferenceSession(source, sess_options=options)

path = os.path.join(target, 'encoder.onnx')
result = onnx.load(path, load_external_data=False)
nodes = [node.op_type for node in result.graph.node]
if nodes != ['EPContext']:
    sys.exit(f'Parts of the encoder stayed with the processor: {nodes}')
# The one node says where the translation is. The format is older than this version of it, which the
# older ONNX Runtime in kritzel would refuse.
result.ir_version = 10
onnx.save(result, path)
print(f'Translated in {time.time() - started:.0f} s.')
